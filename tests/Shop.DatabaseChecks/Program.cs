using Npgsql;
using Shop.Core;
using Shop.Hosting;

var value=Environment.GetEnvironmentVariable("SHOP_TEST_CONNECTION")??throw new InvalidOperationException("SHOP_TEST_CONNECTION required; use a disposable local shop_test database");
var parsed=new NpgsqlConnectionStringBuilder(value);
if(parsed.Host is not ("127.0.0.1" or "localhost") || parsed.Database!="shop_test")throw new InvalidOperationException("Database checks are restricted to localhost and shop_test");
var bootstrap=new NpgsqlConnectionStringBuilder(value){Database="postgres"};
await using(var admin=NpgsqlDataSource.Create(bootstrap.ConnectionString))
{
    await using var exists=admin.CreateCommand("SELECT count(*) FROM pg_database WHERE datname='shop_test'");
    if((long)(await exists.ExecuteScalarAsync())! ==0){await using var create=admin.CreateCommand("CREATE DATABASE shop_test");await create.ExecuteNonQueryAsync();}
}
await using var source=NpgsqlDataSource.Create(value);
await using(var schema=source.CreateCommand(await File.ReadAllTextAsync("scripts/schema.sql")))await schema.ExecuteNonQueryAsync();
var checks=0;
void Check(bool condition,string name){if(!condition)throw new Exception(name);Console.WriteLine("PASS "+name);checks++;}
var catalog=new PostgresStore(source,ServiceKind.Catalog);var orders=new PostgresStore(source,ServiceKind.Orders);
var owner="sql-"+Guid.NewGuid();var product=(await catalog.Product("NOTEBOOK-01",default))!;
var input=new PlaceOrder(product.Sku,2);var key=Guid.NewGuid().ToString();
var attempts=await Task.WhenAll(Enumerable.Range(0,20).Select(_=>orders.Insert(Rules.Create(owner,key,input,product),input,default)));
Check(attempts.Select(o=>o.Id).Distinct().Count()==1,"SQL uniqueness reconciles twenty concurrent identical requests");
Check((await orders.Orders(owner,default)).Count==1,"one durable order belongs to the selected owner");
try{await orders.Insert(Rules.Create(owner,key,new(product.Sku,3),product),new(product.Sku,3),default);throw new Exception("Conflict missing");}
catch(BusinessFault error){Check(error.Status==409,"same key with changed content is a durable conflict");}
var order=attempts[0];
await catalog.PutProduct(product with{PriceCents=product.PriceCents+100},default);
Check((await orders.Order(order.Id,default))!.UnitPriceCents==product.PriceCents,"catalog edits cannot change an accepted price snapshot");
await catalog.PutProduct(product,default);
async Task<bool> TryChange(string status){try{await orders.Change(order.Id,new(status,1),owner,true,default);return true;}catch(BusinessFault error)when(error.Status==409){return false;}}
var changed=await Task.WhenAll(TryChange("Accepted"),TryChange("Cancelled"));
Check(changed.Count(x=>x)==1,"compare-and-set admits one of two concurrent status changes");
Check((await orders.Order(order.Id,default))!.Version==2,"exactly one transition increments the version");
Check((await orders.Orders("unrelated-"+Guid.NewGuid(),default)).Count==0,"owner-scoped SQL list excludes another customer's purchase");
await orders.Ready(default);await catalog.Ready(default);Check(true,"readiness reaches the actual owned table");
// Create disposable no-login roles, then SET ROLE to exercise actual PostgreSQL grants.
var suffix=Guid.NewGuid().ToString("N");var catalogRole="check_catalog_"+suffix;var ordersRole="check_orders_"+suffix;
await using(var grant=source.CreateCommand($"CREATE ROLE {catalogRole}; CREATE ROLE {ordersRole}; GRANT USAGE ON SCHEMA catalog TO {catalogRole}; GRANT SELECT ON catalog.products TO {catalogRole}; GRANT USAGE ON SCHEMA orders TO {ordersRole}; GRANT SELECT ON orders.purchases TO {ordersRole};"))await grant.ExecuteNonQueryAsync();
try
{
    foreach(var (role,allowed,refused) in new[]{(catalogRole,"catalog.products","orders.purchases"),(ordersRole,"orders.purchases","catalog.products")})
    {
        await using var connection=await source.OpenConnectionAsync();
        await using(var command=new NpgsqlCommand($"SET ROLE {role}; SELECT 1 FROM {allowed} LIMIT 1",connection))await command.ExecuteScalarAsync();
        Check(true,role.StartsWith("check_catalog_")?"Catalog role can read Catalog":"Orders role can read Orders");
        try{await using var denied=new NpgsqlCommand($"SELECT 1 FROM {refused} LIMIT 1",connection);await denied.ExecuteScalarAsync();throw new Exception("Cross-schema access allowed");}
        catch(PostgresException error)when(error.SqlState==PostgresErrorCodes.InsufficientPrivilege){Check(true,"cross-schema access is refused by PostgreSQL");}
        await using var reset=new NpgsqlCommand("RESET ROLE",connection);await reset.ExecuteNonQueryAsync();
    }
}
finally
{
    await using var cleanup=source.CreateCommand($"DROP OWNED BY {catalogRole}; DROP OWNED BY {ordersRole}; DROP ROLE {catalogRole}; DROP ROLE {ordersRole};");await cleanup.ExecuteNonQueryAsync();
}
Console.WriteLine($"Database checks passed: {checks}. Native PostgreSQL, not a container or AWS deployment.");
