using System.Security.Cryptography;
using System.Text;

namespace Shop.Core;

public sealed record Product(string Sku, string Name, int PriceCents, bool Available, string Description);
public sealed record ProductChange(string? Description, bool? Available);
public sealed record PlaceOrder(string Sku, int Quantity);
public sealed record StatusChange(string Status, int ExpectedVersion);
public sealed record Purchase(Guid Id, string Owner, string RequestKey, string Fingerprint,
    string Sku, string ProductName, int UnitPriceCents, int Quantity, string Status, int Version,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public int TotalCents => checked(UnitPriceCents * Quantity);
}
public sealed class BusinessFault(string code, int status = 400) : Exception(code)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
}
public static class Rules
{
    public static void Validate(PlaceOrder input)
    {
        if (string.IsNullOrWhiteSpace(input.Sku) || input.Sku.Length > 40 || input.Quantity is < 1 or > 50)
            throw new BusinessFault("invalid_order");
    }
    public static void Validate(Product product)
    {
        if (string.IsNullOrWhiteSpace(product.Sku) || product.Sku.Length > 40 ||
            string.IsNullOrWhiteSpace(product.Name) || product.Name.Length > 120 ||
            product.PriceCents is < 1 or > 1000000 || product.Description is null || product.Description.Length > 4000)
            throw new BusinessFault("invalid_product");
    }
    public static void Validate(ProductChange change)
    {
        if((change.Description is null && change.Available is null) || change.Description is {Length:>4000})
            throw new BusinessFault("invalid_product_change");
    }
    public static string Fingerprint(PlaceOrder input)
    {
        Validate(input);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{input.Sku}\n{input.Quantity}")));
    }
    public static Purchase Create(string owner, string key, PlaceOrder input, Product product)
    {
        Validate(input); Validate(product);
        if (string.IsNullOrWhiteSpace(owner) || !Guid.TryParse(key, out _)) throw new BusinessFault("invalid_identity_or_key");
        if (!product.Available || input.Sku != product.Sku) throw new BusinessFault("product_unavailable", 409);
        var now=DateTimeOffset.UtcNow;
        return new(Guid.NewGuid(), owner, key, Fingerprint(input), product.Sku, product.Name,
            product.PriceCents, input.Quantity, "Submitted", 1, now, now);
    }
    public static Purchase Repeat(Purchase existing, PlaceOrder input)
    {
        if (existing.Fingerprint != Fingerprint(input)) throw new BusinessFault("idempotency_conflict", 409);
        return existing;
    }
    public static Purchase Transition(Purchase order, StatusChange change, string subject, bool staff)
    {
        // A denied caller learns nothing about another customer's order.
        if (!staff && order.Owner != subject) throw new BusinessFault("order_not_found", 404);
        if (order.Version != change.ExpectedVersion) throw new BusinessFault("version_conflict", 409);
        var allowed = (order.Status, change.Status) switch
        {
            ("Submitted", "Accepted") => staff,
            ("Accepted", "Dispatched") => staff,
            ("Submitted", "Cancelled") => true,
            _ => false
        };
        if (!allowed) throw new BusinessFault("invalid_transition", 409);
        return order with { Status = change.Status, Version = checked(order.Version + 1), UpdatedAt = DateTimeOffset.UtcNow };
    }
}
public interface IStore
{
    Task<IReadOnlyList<Product>> Products(CancellationToken ct);
    Task<Product?> Product(string sku, CancellationToken ct);
    Task PutProduct(Product product, CancellationToken ct);
    Task ChangeProduct(string sku, ProductChange change, CancellationToken ct);
    Task<Purchase?> Find(string owner, string requestKey, CancellationToken ct);
    Task<Purchase> Insert(Purchase order, PlaceOrder input, CancellationToken ct);
    Task<IReadOnlyList<Purchase>> Orders(string? owner, CancellationToken ct);
    Task<Purchase?> Order(Guid id, CancellationToken ct);
    Task<Purchase> Change(Guid id, StatusChange change, string subject, bool staff, CancellationToken ct);
    Task Ready(CancellationToken ct);
}
public sealed class MemoryStore : IStore
{
    private readonly object gate = new();
    private readonly Dictionary<string, Product> products = new()
    {
        ["NOTEBOOK-01"] = new("NOTEBOOK-01", "Everyday notebook", 250, true, "An unruled paper notebook.")
    };
    private readonly Dictionary<Guid, Purchase> orders = new();
    public Task<IReadOnlyList<Product>> Products(CancellationToken ct) { lock(gate) return Task.FromResult<IReadOnlyList<Product>>(products.Values.OrderBy(p=>p.Sku).ToArray()); }
    public Task<Product?> Product(string sku, CancellationToken ct) { lock(gate) return Task.FromResult(products.GetValueOrDefault(sku)); }
    public Task PutProduct(Product product, CancellationToken ct) { Rules.Validate(product); lock(gate) products[product.Sku]=product; return Task.CompletedTask; }
    public Task ChangeProduct(string sku,ProductChange change,CancellationToken ct)
    {
        Rules.Validate(change);
        lock(gate)
        {
            var current=products.GetValueOrDefault(sku)??throw new BusinessFault("product_not_found",404);
            products[sku]=current with {Description=change.Description??current.Description,Available=change.Available??current.Available};
        }
        return Task.CompletedTask;
    }
    public Task<Purchase?> Find(string owner, string key, CancellationToken ct) { lock(gate) return Task.FromResult(orders.Values.SingleOrDefault(o=>o.Owner==owner && o.RequestKey==key)); }
    public Task<Purchase> Insert(Purchase order, PlaceOrder input, CancellationToken ct)
    {
        lock(gate)
        {
            var existing=orders.Values.SingleOrDefault(o=>o.Owner==order.Owner && o.RequestKey==order.RequestKey);
            if(existing is not null) return Task.FromResult(Rules.Repeat(existing,input));
            orders.Add(order.Id,order); return Task.FromResult(order);
        }
    }
    public Task<IReadOnlyList<Purchase>> Orders(string? owner, CancellationToken ct) { lock(gate) return Task.FromResult<IReadOnlyList<Purchase>>(orders.Values.Where(o=>owner is null || o.Owner==owner).OrderBy(o=>o.Id).Take(100).ToArray()); }
    public Task<Purchase?> Order(Guid id, CancellationToken ct) { lock(gate) return Task.FromResult(orders.GetValueOrDefault(id)); }
    public Task<Purchase> Change(Guid id, StatusChange change, string subject, bool staff, CancellationToken ct)
    {
        lock(gate)
        {
            var order=orders.GetValueOrDefault(id) ?? throw new BusinessFault("order_not_found",404);
            var updated=Rules.Transition(order,change,subject,staff); orders[id]=updated; return Task.FromResult(updated);
        }
    }
    public Task Ready(CancellationToken ct) => Task.CompletedTask;
}
