using Npgsql;
using Shop.Core;

namespace Shop.Hosting;

public sealed class PostgresStore(NpgsqlDataSource source, ServiceKind kind) : IStore
{
    private string Catalog => kind==ServiceKind.Legacy ? "legacy.products" : "catalog.products";
    private string Purchases => kind==ServiceKind.Legacy ? "legacy.orders" : "orders.purchases";
    private const string Columns = "id,owner,request_key,fingerprint,sku,product_name,unit_price_cents,quantity,status,version,created_at,updated_at";
    private static Purchase Read(NpgsqlDataReader r) => new(r.GetGuid(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetString(5),r.GetInt32(6),r.GetInt32(7),r.GetString(8),r.GetInt32(9),r.GetFieldValue<DateTimeOffset>(10),r.GetFieldValue<DateTimeOffset>(11));
    private async Task<IReadOnlyList<Purchase>> Query(string sql, CancellationToken ct, params object[] values)
    {
        await using var cmd=source.CreateCommand(sql);
        foreach(var value in values) cmd.Parameters.Add(new NpgsqlParameter { Value=value });
        await using var reader=await cmd.ExecuteReaderAsync(ct); var result=new List<Purchase>();
        while(await reader.ReadAsync(ct)) result.Add(Read(reader)); return result;
    }
    public async Task<IReadOnlyList<Product>> Products(CancellationToken ct)
    {
        await using var cmd=source.CreateCommand($"SELECT sku,name,price_cents,available,description FROM {Catalog} ORDER BY sku LIMIT 100");
        await using var r=await cmd.ExecuteReaderAsync(ct); var result=new List<Product>();
        while(await r.ReadAsync(ct)) result.Add(new(r.GetString(0),r.GetString(1),r.GetInt32(2),r.GetBoolean(3),r.GetString(4))); return result;
    }
    public async Task<Product?> Product(string sku,CancellationToken ct)
    {
        await using var cmd=source.CreateCommand($"SELECT sku,name,price_cents,available,description FROM {Catalog} WHERE sku=$1");
        cmd.Parameters.Add(new NpgsqlParameter {Value=sku}); await using var r=await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new(r.GetString(0),r.GetString(1),r.GetInt32(2),r.GetBoolean(3),r.GetString(4)) : null;
    }
    public async Task PutProduct(Product p,CancellationToken ct)
    {
        Rules.Validate(p);
        await using var cmd=source.CreateCommand($"INSERT INTO {Catalog} (sku,name,price_cents,available,description) VALUES ($1,$2,$3,$4,$5) ON CONFLICT(sku) DO UPDATE SET name=EXCLUDED.name,price_cents=EXCLUDED.price_cents,available=EXCLUDED.available,description=EXCLUDED.description");
        foreach(var value in new object[]{p.Sku,p.Name,p.PriceCents,p.Available,p.Description})cmd.Parameters.Add(new NpgsqlParameter {Value=value});
        await cmd.ExecuteNonQueryAsync(ct);
    }
    public async Task ChangeProduct(string sku,ProductChange change,CancellationToken ct)
    {
        Rules.Validate(change);
        await using var cmd=source.CreateCommand($"UPDATE {Catalog} SET description=COALESCE($1,description),available=COALESCE($2,available) WHERE sku=$3");
        cmd.Parameters.Add(new NpgsqlParameter {NpgsqlDbType=NpgsqlTypes.NpgsqlDbType.Text,Value=(object?)change.Description??DBNull.Value});
        cmd.Parameters.Add(new NpgsqlParameter {NpgsqlDbType=NpgsqlTypes.NpgsqlDbType.Boolean,Value=(object?)change.Available??DBNull.Value});
        cmd.Parameters.Add(new NpgsqlParameter {Value=sku});
        if(await cmd.ExecuteNonQueryAsync(ct)!=1)throw new BusinessFault("product_not_found",404);
    }
    public async Task<Purchase?> Find(string owner,string key,CancellationToken ct) => (await Query($"SELECT {Columns} FROM {Purchases} WHERE owner=$1 AND request_key=$2",ct,owner,key)).SingleOrDefault();
    public async Task<Purchase?> Order(Guid id,CancellationToken ct) => (await Query($"SELECT {Columns} FROM {Purchases} WHERE id=$1",ct,id)).SingleOrDefault();
    public Task<IReadOnlyList<Purchase>> Orders(string? owner,CancellationToken ct) => owner is null ? Query($"SELECT {Columns} FROM {Purchases} ORDER BY id LIMIT 100",ct) : Query($"SELECT {Columns} FROM {Purchases} WHERE owner=$1 ORDER BY id LIMIT 100",ct,owner);
    public async Task<Purchase> Insert(Purchase o,PlaceOrder input,CancellationToken ct)
    {
        var rows=await Query($"INSERT INTO {Purchases} ({Columns}) VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12) ON CONFLICT(owner,request_key) DO NOTHING RETURNING {Columns}",ct,o.Id,o.Owner,o.RequestKey,o.Fingerprint,o.Sku,o.ProductName,o.UnitPriceCents,o.Quantity,o.Status,o.Version,o.CreatedAt,o.UpdatedAt);
        if(rows.Count==1)return rows[0];
        var existing=await Find(o.Owner,o.RequestKey,ct) ?? throw new InvalidOperationException("Conflicting order disappeared");
        return Rules.Repeat(existing,input);
    }
    public async Task<Purchase> Change(Guid id,StatusChange change,string subject,bool staff,CancellationToken ct)
    {
        var order=await Order(id,ct) ?? throw new BusinessFault("order_not_found",404);
        var next=Rules.Transition(order,change,subject,staff);
        var rows=await Query($"UPDATE {Purchases} SET status=$1,version=$2,updated_at=$5 WHERE id=$3 AND version=$4 RETURNING {Columns}",ct,next.Status,next.Version,id,order.Version,next.UpdatedAt);
        return rows.Count==1 ? rows[0] : throw new BusinessFault("version_conflict",409);
    }
    public async Task Ready(CancellationToken ct)
    {
        var table=kind==ServiceKind.Orders?Purchases:Catalog;
        await using var cmd=source.CreateCommand($"SELECT 1 FROM {table} LIMIT 0"); await cmd.ExecuteNonQueryAsync(ct);
    }
}
