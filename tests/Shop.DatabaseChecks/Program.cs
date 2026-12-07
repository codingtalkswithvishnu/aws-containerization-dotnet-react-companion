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
await using(var target=source.CreateCommand(await File.ReadAllTextAsync("scripts/target-schema.sql")))await target.ExecuteNonQueryAsync();
await using(var schema=source.CreateCommand(await File.ReadAllTextAsync("scripts/schema.sql")))await schema.ExecuteNonQueryAsync();
await using(var seed=source.CreateCommand(await File.ReadAllTextAsync("scripts/seed-target.sql")))await seed.ExecuteNonQueryAsync();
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
await catalog.PutProduct(product with{PriceCents=900,Available=true},default);
await Task.WhenAll(catalog.ChangeProduct(product.Sku,new("Reviewed SQL wording",null),default),catalog.ChangeProduct(product.Sku,new(null,false),default));
var edited=(await catalog.Product(product.Sku,default))!;
Check(edited.PriceCents==900 && !edited.Available && edited.Description=="Reviewed SQL wording","concurrent partial product edits preserve price and each other's independent fields");
try{await catalog.ChangeProduct("missing-"+Guid.NewGuid(),new("text",null),default);throw new Exception("Missing product patched");}
catch(BusinessFault error){Check(error.Status==404,"partial SQL update refuses a missing product");}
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
// An optional local outbox/inbox lab, deliberately separate from the shop tables.
await using(var reset=source.CreateCommand("DROP SCHEMA IF EXISTS lab_outbox CASCADE"))await reset.ExecuteNonQueryAsync();
async Task Lab(string name)
{
    await using var command=source.CreateCommand(await File.ReadAllTextAsync("learning/outbox/"+name));await command.ExecuteNonQueryAsync();
}
async Task<long> Count(string sql){await using var command=source.CreateCommand(sql);return (long)(await command.ExecuteScalarAsync())!;}
await Lab("01-prepare.sql");await Lab("02-commit.sql");
try{await Lab("03-fail-before-commit.sql");throw new Exception("Expected controlled transaction failure");}
catch(PostgresException error)when(error.SqlState=="P0001"){}
Check(await Count("SELECT count(*) FROM lab_outbox.operations WHERE operation_id='10000000-0000-0000-0000-000000000002'")==0,"failed state/outbox transaction leaves no partial operation");
Check(await Count("SELECT count(*) FROM lab_outbox.operations")==1 && await Count("SELECT count(*) FROM lab_outbox.outbox")==1,"successful state and outbox obligation commit together");
await Lab("04-relay-fixture.sql");await Lab("04-relay-fixture.sql");
Check(await Count("SELECT count(*) FROM lab_outbox.deliveries")==2 && await Count("SELECT count(DISTINCT event_id) FROM lab_outbox.deliveries")==1,"two controlled deliveries retain one business event identity");
await Task.WhenAll(Lab("05-consume.sql"),Lab("05-consume.sql"));await Lab("05-consume.sql");
Check(await Count("SELECT count(*) FROM lab_outbox.effects")==1,"concurrent and repeated inbox consumers commit one local effect");
try
{
    await using var invalid=source.CreateCommand("INSERT INTO lab_outbox.outbox VALUES('20000000-0000-0000-0000-000000000099','10000000-0000-0000-0000-000000000001','{}')");await invalid.ExecuteNonQueryAsync();throw new Exception("Invalid envelope accepted");
}
catch(PostgresException error)when(error.SqlState==PostgresErrorCodes.CheckViolation){Check(true,"publication contract refuses missing event type");}

// Exercise the real bounded migration tool in a fresh database owned by this check.
var migrationName="shop_test_migration_"+Guid.NewGuid().ToString("N");
await using(var admin=NpgsqlDataSource.Create(bootstrap.ConnectionString))
{
    await using(var create=admin.CreateCommand($"CREATE DATABASE {migrationName}"))await create.ExecuteNonQueryAsync();
    try
    {
        var migrationConnection=new NpgsqlConnectionStringBuilder(value){Database=migrationName}.ConnectionString;
        async Task<int> Tool(string mode,bool writersStopped,bool seed=false)
        {
            var start=new System.Diagnostics.ProcessStartInfo("dotnet"){RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false};
            foreach(var argument in new[]{"run","--project","src/Shop.DataTool","--",mode})start.ArgumentList.Add(argument);
            start.Environment["SHOP_ADMIN_CONNECTION"]=migrationConnection;
            foreach(var name in new[]{"CATALOG_DB_PASSWORD","ORDERS_DB_PASSWORD","LEGACY_DB_PASSWORD"})start.Environment[name]="synthetic-migration-"+Guid.NewGuid().ToString("N");
            if(mode=="initialize-cloud-target")start.Environment.Remove("LEGACY_DB_PASSWORD");
            start.Environment["SHOP_SEED_SYNTHETIC_TARGET"]=seed?"true":"false";
            start.Environment["SHOP_WRITERS_STOPPED"]=writersStopped?"true":"false";
            using var process=System.Diagnostics.Process.Start(start)!;
            var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();await Task.WhenAll(stdout,stderr);
            if(mode=="initialize" && process.ExitCode!=0)throw new Exception("Migration initialization failed: "+await stderr);
            return process.ExitCode;
        }
        Check(await Tool("initialize-cloud-target",false)==0,"cloud target bootstrap needs no legacy password");
        await using(var targetOnly=NpgsqlDataSource.Create(migrationConnection))
        {
            await using var state=targetOnly.CreateCommand("SELECT (SELECT count(*) FROM pg_namespace WHERE nspname='legacy'),(SELECT count(*) FROM catalog.products),(SELECT count(*) FROM orders.purchases),has_table_privilege('catalog_runtime','catalog.products','UPDATE'),has_table_privilege('orders_runtime','orders.purchases','INSERT')");
            await using var reader=await state.ExecuteReaderAsync();await reader.ReadAsync();
            Check(reader.GetInt64(0)==0 && reader.GetInt64(1)==0 && reader.GetInt64(2)==0 && reader.GetBoolean(3) && reader.GetBoolean(4),"cloud bootstrap creates target grants without legacy schema or implicit seed");
        }
        Check(await Tool("initialize-cloud-target",false,true)==0,"synthetic cloud seed is explicitly enabled");
        await using(var seeded=NpgsqlDataSource.Create(migrationConnection))
        {
            await using var fixture=seeded.CreateCommand("SELECT count(*) FROM catalog.products WHERE sku='NOTEBOOK-01'");
            Check((long)(await fixture.ExecuteScalarAsync())! ==1,"explicit cloud fixture supplies the known product");
            await using var clear=seeded.CreateCommand("DELETE FROM catalog.products");await clear.ExecuteNonQueryAsync();
        }
        Check(await Tool("initialize",false)==0,"migration initialization creates empty target schemas and scoped logins");
        await using var migrated=NpgsqlDataSource.Create(migrationConnection);
        var oldStore=new PostgresStore(migrated,ServiceKind.Legacy);var newStore=new PostgresStore(migrated,ServiceKind.Orders);
        var item=(await oldStore.Product("NOTEBOOK-01",default))!;var intent=new PlaceOrder(item.Sku,2);
        var original=await oldStore.Insert(Rules.Create("migration-customer",Guid.NewGuid().ToString(),intent,item),intent,default);
        Check(await Tool("copy-orders",false)!=0,"writer-freeze acknowledgement is required before copying");
        Check(await Tool("copy-catalog",true)==0 && await Tool("copy-orders",true)==0,"bounded catalog and order copies reconcile successfully");
        var copy=(await newStore.Order(original.Id,default))!;
        Check(copy.Owner==original.Owner && copy.RequestKey==original.RequestKey && copy.TotalCents==original.TotalCents && copy.CreatedAt==original.CreatedAt,"migration preserves identity, duplicate protection, price and acceptance timestamp");
        await using(var conflict=migrated.CreateCommand("UPDATE catalog.products SET price_cents=999 WHERE sku='NOTEBOOK-01'"))await conflict.ExecuteNonQueryAsync();
        Check(await Tool("copy-catalog",true)!=0,"a conflicting nonempty target is refused rather than overwritten");
    }
    finally
    {
        NpgsqlConnection.ClearAllPools();
        await using var drop=admin.CreateCommand($"DROP DATABASE {migrationName} WITH (FORCE)");await drop.ExecuteNonQueryAsync();
    }
}
Console.WriteLine($"Database checks passed: {checks}. PostgreSQL transactions and controlled migration/transport fixtures, not live AWS integration.");
