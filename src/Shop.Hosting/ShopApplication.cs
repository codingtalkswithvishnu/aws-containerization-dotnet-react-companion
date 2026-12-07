using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http.Json;
using Npgsql;
using Shop.Core;
using Amazon.BedrockRuntime;

namespace Shop.Hosting;

public enum ServiceKind { Legacy, Catalog, Orders }
public static class ShopApplication
{
    public static WebApplication Build(string[] args,ServiceKind kind,Action<WebApplicationBuilder>? configure=null)
    {
        var builder=WebApplication.CreateBuilder(args); configure?.Invoke(builder);
        builder.Logging.ClearProviders(); builder.Logging.AddJsonConsole();
        builder.Services.Configure<JsonOptions>(o=>o.SerializerOptions.PropertyNamingPolicy=System.Text.Json.JsonNamingPolicy.CamelCase);
        ShopAuthentication.Add(builder);
        var draftMode=builder.Configuration["Drafts:Mode"]??"Disabled";
        if(draftMode=="Local")
        {
            if(!builder.Environment.IsDevelopment())throw new InvalidOperationException("Local drafts require Development");
            builder.Services.AddSingleton<IDescriptionDrafts,LocalDrafts>();
        }
        else if(draftMode=="Bedrock")
        {
            var model=builder.Configuration["Drafts:ModelId"]??throw new InvalidOperationException("Drafts__ModelId required");
            builder.Services.AddSingleton<IAmazonBedrockRuntime>(_=>new AmazonBedrockRuntimeClient(new AmazonBedrockRuntimeConfig{MaxErrorRetry=1}));
            builder.Services.AddSingleton<IDescriptionDrafts>(sp=>new BoundedDrafts(new BedrockDrafts(sp.GetRequiredService<IAmazonBedrockRuntime>(),model),2));
        }
        else if(draftMode=="Disabled")builder.Services.AddSingleton<IDescriptionDrafts,DisabledDrafts>();
        else throw new InvalidOperationException("Unknown draft mode");
        var memory=builder.Configuration.GetValue<bool>("MemoryStore");
        if(memory)
        {
            if(!builder.Environment.IsDevelopment())throw new InvalidOperationException("In-memory store is only a local checkpoint");
            builder.Services.AddSingleton<IStore,MemoryStore>();
        }
        else
        {
            var connection=builder.Configuration.GetConnectionString("Shop");
            if(connection is null)
            {
                var pg=new NpgsqlConnectionStringBuilder
                {
                    Host=builder.Configuration["DB_HOST"]??throw new InvalidOperationException("DB_HOST required"),
                    Database=builder.Configuration["DB_NAME"]??"shop",
                    Username=builder.Configuration["DB_USER"]??throw new InvalidOperationException("DB_USER required"),
                    Password=builder.Configuration["DB_PASSWORD"]??throw new InvalidOperationException("DB_PASSWORD required"),
                    MaxPoolSize=10,Timeout=3,CommandTimeout=5,
                    SslMode=SslMode.VerifyFull,
                    RootCertificate=builder.Configuration["DB_ROOT_CERT"]??"/app/certs/rds.pem"
                };
                connection=pg.ConnectionString;
            }
            builder.Services.AddSingleton(NpgsqlDataSource.Create(connection));
            builder.Services.AddSingleton<IStore>(sp=>new PostgresStore(sp.GetRequiredService<NpgsqlDataSource>(),kind));
        }
        builder.Services.AddHttpClient("catalog",client=>
        {
            var address=builder.Configuration["CatalogUrl"];
            if(address is not null)client.BaseAddress=new Uri(address);
            client.Timeout=TimeSpan.FromSeconds(3);
        });
        builder.WebHost.ConfigureKestrel(options=>options.Limits.MaxRequestBodySize=16384);
        var app=builder.Build();
        app.Use(async(context,next)=>
        {
            Activity? created=null;
            if(Activity.Current is null)
            {
                created=new Activity("Shop.Http").SetIdFormat(ActivityIdFormat.W3C);
                if(ActivityContext.TryParse(context.Request.Headers["traceparent"].ToString(),context.Request.Headers["tracestate"].ToString(),out var parent))
                    created.SetParentId(parent.TraceId,parent.SpanId,parent.TraceFlags);
                created.Start();
            }
            using var correlation=created;
            context.Response.Headers["X-Trace-Id"]=Activity.Current?.TraceId.ToString()??context.TraceIdentifier;
            var watch=Stopwatch.StartNew();
            try { await next(); }
            catch(BusinessFault error){ context.Response.StatusCode=error.Status; await context.Response.WriteAsJsonAsync(new{error=error.Code,traceId=Activity.Current?.TraceId.ToString()??context.TraceIdentifier}); }
            catch(BadHttpRequestException){ context.Response.StatusCode=400; await context.Response.WriteAsJsonAsync(new{error="invalid_request"}); }
            catch(Exception error) when(error is HttpRequestException or TaskCanceledException)
            {context.Response.StatusCode=503; await context.Response.WriteAsJsonAsync(new{error="dependency_unavailable"});}
            catch(Amazon.Runtime.AmazonServiceException error){app.Logger.LogWarning("AWS dependency failed {Type}",error.GetType().Name);context.Response.StatusCode=503;await context.Response.WriteAsJsonAsync(new{error="ai_dependency_unavailable"});}
            catch(Exception error){app.Logger.LogError(error,"Request failed {TraceId}",Activity.Current?.TraceId);context.Response.StatusCode=500;await context.Response.WriteAsJsonAsync(new{error="internal_error"});}
            finally {app.Logger.LogInformation("HTTP {Method} {Path} {Status} {ElapsedMs} {TraceId}",context.Request.Method,context.Request.Path.Value,context.Response.StatusCode,watch.ElapsedMilliseconds,Activity.Current?.TraceId.ToString()??context.TraceIdentifier);}
        });
        app.UseAuthentication(); app.UseAuthorization();
        app.MapGet("/health/live",()=>Results.Ok(new{status="alive",service=kind.ToString()}));
        if(kind is ServiceKind.Legacy or ServiceKind.Catalog)
        {
            object BrowserConfig(HttpContext context)
            {
                context.Response.Headers.CacheControl="no-store";
                return new{demoAuth=builder.Configuration.GetValue<bool>("DemoAuth"),draftsEnabled=draftMode!="Disabled",apiBase="",authDomain=builder.Configuration["Auth:Domain"]??"",clientId=builder.Configuration["Auth:ClientId"]??""};
            }
            app.MapGet("/config.json",BrowserConfig);
            app.MapGet("/staff/config.json",BrowserConfig);
        }
        app.MapGet("/health/ready",async(IStore store,CancellationToken ct)=>
        {
            try {await store.Ready(ct);return Results.Ok(new{status="ready"});}
            catch(Exception error) when(error is not OperationCanceledException){return Results.StatusCode(503);}
        });
        var remoteCatalog=kind==ServiceKind.Orders || !string.IsNullOrWhiteSpace(builder.Configuration["CatalogUrl"]);
        if(kind==ServiceKind.Catalog || (kind==ServiceKind.Legacy && !remoteCatalog))
        {
            app.MapGet("/api/products",async(IStore store,CancellationToken ct)=>Results.Ok(await store.Products(ct)));
            app.MapGet("/api/products/{sku}",async(string sku,IStore store,CancellationToken ct)=>await store.Product(sku,ct) is {} product ? Results.Ok(product) : Results.NotFound());
            app.MapPut("/api/products/{sku}",async(string sku,Product product,IStore store,CancellationToken ct)=>
            {if(sku!=product.Sku)throw new BusinessFault("sku_mismatch");await store.PutProduct(product,ct);return Results.NoContent();}).RequireAuthorization("staff");
            app.MapPatch("/api/products/{sku}",async(string sku,ProductChange change,IStore store,CancellationToken ct)=>
            {await store.ChangeProduct(sku,change,ct);return Results.NoContent();}).RequireAuthorization("staff");
            app.MapPost("/api/products/{sku}/description-draft",async(string sku,IStore store,IDescriptionDrafts drafts,CancellationToken ct)=>
            {
                var product=await store.Product(sku,ct)??throw new BusinessFault("product_not_found",404);
                return Results.Ok(new{text=await drafts.Draft(product,ct),reviewRequired=true});
            }).RequireAuthorization("staff");
        }
        if(kind is ServiceKind.Legacy or ServiceKind.Orders)
        {
            app.MapPost("/api/orders",async(PlaceOrder input,HttpContext context,IStore store,IHttpClientFactory factory,CancellationToken ct)=>
            {
                Rules.Validate(input); var subject=ShopAuthentication.Subject(context.User);
                var key=context.Request.Headers["Idempotency-Key"].ToString();
                if(!Guid.TryParse(key,out _))throw new BusinessFault("invalid_idempotency_key");
                var existing=await store.Find(subject,key,ct);
                if(existing is not null)
                {
                    var repeated=Rules.Repeat(existing,input);
                    app.Logger.LogInformation("Order result {OrderId} {Outcome} {Version} {TraceId}",repeated.Id,"KnownOperation",repeated.Version,Activity.Current?.TraceId.ToString()??context.TraceIdentifier);
                    return Results.Ok(repeated);
                }
                Product? product;
                if(kind==ServiceKind.Legacy && !remoteCatalog)product=await store.Product(input.Sku,ct);
                else
                {
                    var client=factory.CreateClient("catalog");
                    using var response=await client.GetAsync($"api/products/{Uri.EscapeDataString(input.Sku)}",ct);
                    if(response.StatusCode==HttpStatusCode.NotFound)product=null;
                    else {response.EnsureSuccessStatusCode();product=await response.Content.ReadFromJsonAsync<Product>(ct);}
                }
                if(product is null)throw new BusinessFault("product_not_found",404);
                var saved=await store.Insert(Rules.Create(subject,key,input,product),input,ct);
                app.Logger.LogInformation("Order result {OrderId} {Outcome} {Version} {TraceId}",saved.Id,"RecordedOrConcurrent",saved.Version,Activity.Current?.TraceId.ToString()??context.TraceIdentifier);
                return Results.Ok(saved);
            }).RequireAuthorization();
            app.MapGet("/api/orders",async(HttpContext context,IStore store,CancellationToken ct)=>Results.Ok(await store.Orders(ShopAuthentication.Staff(context.User)?null:ShopAuthentication.Subject(context.User),ct))).RequireAuthorization();
            app.MapGet("/api/orders/{id:guid}",async(Guid id,HttpContext context,IStore store,CancellationToken ct)=>
            {
                var order=await store.Order(id,ct);
                return order is null || (!ShopAuthentication.Staff(context.User)&&order.Owner!=ShopAuthentication.Subject(context.User)) ? Results.NotFound() : Results.Ok(order);
            }).RequireAuthorization();
            app.MapPatch("/api/orders/{id:guid}",async(Guid id,StatusChange change,HttpContext context,IStore store,CancellationToken ct)=>
            {
                var updated=await store.Change(id,change,ShopAuthentication.Subject(context.User),ShopAuthentication.Staff(context.User),ct);
                app.Logger.LogInformation("Order transition {OrderId} {OrderStatus} {Version} {TraceId}",updated.Id,updated.Status,updated.Version,Activity.Current?.TraceId.ToString()??context.TraceIdentifier);
                return Results.Ok(updated);
            }).RequireAuthorization();
        }
        return app;
    }
}
