using Npgsql;
using System.Security.Cryptography;
using System.Text;

if(args.Length!=1 || args[0] is not ("initialize" or "initialize-target" or "initialize-cloud-target" or "copy-catalog" or "copy-orders"))
    throw new ArgumentException("Use initialize, initialize-target, initialize-cloud-target, copy-catalog or copy-orders from the companion root");
var cloud=args[0]=="initialize-cloud-target";
string Required(string name)=>Environment.GetEnvironmentVariable(name)??throw new InvalidOperationException(name+" required");
var connection=Environment.GetEnvironmentVariable("SHOP_ADMIN_CONNECTION");
if(connection is null)
{
    if(!cloud)throw new InvalidOperationException("SHOP_ADMIN_CONNECTION required");
    connection=new NpgsqlConnectionStringBuilder{Host=Required("DB_HOST"),Database=Required("DB_NAME"),Username=Required("DB_ADMIN_USER"),Password=Required("DB_ADMIN_PASSWORD"),SslMode=SslMode.VerifyFull,RootCertificate=Path.GetFullPath("certs/rds.pem"),Timeout=10,CommandTimeout=60,MaxPoolSize=2}.ConnectionString;
}
await using var source=NpgsqlDataSource.Create(connection);
await using var database=await source.OpenConnectionAsync();
await using(var timezone=new NpgsqlCommand("SET TIME ZONE 'UTC'",database))await timezone.ExecuteNonQueryAsync();
if(args[0] is "initialize" or "initialize-target" or "initialize-cloud-target")
{
    var schema=await File.ReadAllTextAsync("scripts/target-schema.sql");
    if(!cloud)schema+="\n"+await File.ReadAllTextAsync("scripts/schema.sql");
    await using(var command=new NpgsqlCommand(schema,database))await command.ExecuteNonQueryAsync();
    if(args[0]=="initialize-target" || (cloud && Environment.GetEnvironmentVariable("SHOP_SEED_SYNTHETIC_TARGET")=="true"))
    {
        await using var seed=new NpgsqlCommand(await File.ReadAllTextAsync("scripts/seed-target.sql"),database);await seed.ExecuteNonQueryAsync();
    }
    foreach(var (name,variable,schemaName,table) in new[]{("catalog_runtime","CATALOG_DB_PASSWORD","catalog","products"),("orders_runtime","ORDERS_DB_PASSWORD","orders","purchases"),("legacy_runtime","LEGACY_DB_PASSWORD","legacy","")})
    {
        if(cloud && schemaName=="legacy")continue;
        var password=Environment.GetEnvironmentVariable(variable)??throw new InvalidOperationException(variable+" required");
        await using var format=new NpgsqlCommand("SELECT format('DO $block$ BEGIN IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname=%L) THEN CREATE ROLE %I LOGIN; END IF; END $block$; ALTER ROLE %I PASSWORD %L', $1::text,$1::text,$1::text,$2::text)",database);
        format.Parameters.Add(new NpgsqlParameter{Value=name});format.Parameters.Add(new NpgsqlParameter{Value=password});
        var sql=(string)(await format.ExecuteScalarAsync())!;
        await using(var create=new NpgsqlCommand(sql,database))await create.ExecuteNonQueryAsync();
        var grants=$"GRANT USAGE ON SCHEMA {schemaName} TO {name}; GRANT SELECT,INSERT,UPDATE ON "+(table==""?$"ALL TABLES IN SCHEMA {schemaName}":$"{schemaName}.{table}")+$" TO {name};";
        await using(var grant=new NpgsqlCommand(grants,database))await grant.ExecuteNonQueryAsync();
    }
    Console.WriteLine("Initialized schemas and scoped runtime roles. No credentials printed.");
}
else
{
    if(Environment.GetEnvironmentVariable("SHOP_WRITERS_STOPPED")!="true")throw new InvalidOperationException("Stop the source and target writers, then set SHOP_WRITERS_STOPPED=true for this bounded cutover");
    var from=args[0]=="copy-catalog"?"legacy.products":"legacy.orders";
    var to=args[0]=="copy-catalog"?"catalog.products":"orders.purchases";
    // This bounded same-database teaching cutover requires the old writers stopped.
    await using var transaction=await database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
    await using(var command=new NpgsqlCommand($"LOCK TABLE {from}, {to} IN ACCESS EXCLUSIVE MODE;",database,transaction))await command.ExecuteNonQueryAsync();
    await using(var countTarget=new NpgsqlCommand($"SELECT count(*) FROM {to}",database,transaction))
    {
        if((long)(await countTarget.ExecuteScalarAsync())! ==0)
        {
            await using var copy=new NpgsqlCommand($"INSERT INTO {to} SELECT * FROM {from}",database,transaction);await copy.ExecuteNonQueryAsync();
        }
        // An existing identical snapshot is accepted, but conflicting target data is never overwritten.
    }
    await using(var check=new NpgsqlCommand($"SELECT count(*) FROM ((SELECT * FROM {from} EXCEPT ALL SELECT * FROM {to}) UNION ALL (SELECT * FROM {to} EXCEPT ALL SELECT * FROM {from})) differences",database,transaction))
        if((long)(await check.ExecuteScalarAsync())! !=0)throw new InvalidOperationException("Reconciliation failed");
    await using var proof=new NpgsqlCommand($"SELECT count(*), COALESCE(string_agg(row_to_json(t)::text, E'\\n' ORDER BY row_to_json(t)::text),'') FROM {to} t",database,transaction);
    await using var reader=await proof.ExecuteReaderAsync();await reader.ReadAsync();
    var count=reader.GetInt64(0);var digest=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(reader.GetString(1))));
    await reader.DisposeAsync();await transaction.CommitAsync();
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{from,to,count,sha256=digest,reconciled=true}));
}
