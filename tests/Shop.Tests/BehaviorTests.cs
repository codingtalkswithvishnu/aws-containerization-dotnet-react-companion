using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Shop.Core;
using Shop.Hosting;
using Xunit;
using System.Security.Claims;
using System.Security.Cryptography;
using System.IdentityModel.Tokens.Jwt;
using Microsoft.IdentityModel.Tokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;

namespace Shop.Tests;

public sealed class BehaviorTests
{
    private static readonly Product Notebook=new("NOTEBOOK-01","Notebook",250,true,"Paper notebook");
    [Theory]
    [InlineData(0)] [InlineData(-1)] [InlineData(51)]
    public void Invalid_quantity_is_rejected(int quantity)=>Assert.Throws<BusinessFault>(()=>Rules.Validate(new PlaceOrder("NOTEBOOK-01",quantity)));
    [Fact]
    public void Accepted_price_is_a_snapshot()
    {
        var order=Rules.Create("alice",Guid.NewGuid().ToString(),new("NOTEBOOK-01",2),Notebook);
        var changed=Notebook with{PriceCents=900};
        Assert.Equal(500,order.TotalCents);Assert.Equal(900,changed.PriceCents);
    }
    [Fact]
    public async Task Concurrent_retries_create_one_order()
    {
        var store=new MemoryStore(); var key=Guid.NewGuid().ToString();var input=new PlaceOrder("NOTEBOOK-01",2);
        var rows=await Task.WhenAll(Enumerable.Range(0,20).Select(_=>store.Insert(Rules.Create("alice",key,input,Notebook),input,default)));
        Assert.Single(rows.Select(o=>o.Id).Distinct());Assert.Single(await store.Orders("alice",default));
    }
    [Fact]
    public async Task Changed_content_under_same_key_is_a_conflict()
    {
        var store=new MemoryStore();var key=Guid.NewGuid().ToString();var input=new PlaceOrder("NOTEBOOK-01",2);
        await store.Insert(Rules.Create("alice",key,input,Notebook),input,default);
        var changed=new PlaceOrder("NOTEBOOK-01",3);
        await Assert.ThrowsAsync<BusinessFault>(()=>store.Insert(Rules.Create("alice",key,changed,Notebook),changed,default));
    }
    [Fact]
    public void Another_customer_cannot_cancel_an_order()
    {
        var order=Rules.Create("alice",Guid.NewGuid().ToString(),new("NOTEBOOK-01",2),Notebook);
        var fault=Assert.Throws<BusinessFault>(()=>Rules.Transition(order,new("Cancelled",1),"bob",false));Assert.Equal(404,fault.Status);
    }
    [Fact]
    public void Customer_cannot_accept_an_order()
    {
        var order=Rules.Create("alice",Guid.NewGuid().ToString(),new("NOTEBOOK-01",2),Notebook);
        Assert.Throws<BusinessFault>(()=>Rules.Transition(order,new("Accepted",1),"alice",false));
    }
    [Fact]
    public async Task Status_updates_use_optimistic_concurrency()
    {
        var store=new MemoryStore();var input=new PlaceOrder("NOTEBOOK-01",1);
        var order=await store.Insert(Rules.Create("alice",Guid.NewGuid().ToString(),input,Notebook),input,default);
        var accepted=await store.Change(order.Id,new("Accepted",1),"operator",true,default);
        Assert.Equal(2,accepted.Version);
        await Assert.ThrowsAsync<BusinessFault>(()=>store.Change(order.Id,new("Cancelled",1),"alice",false,default));
    }
    [Fact]
    public async Task Customer_reads_are_scoped_by_owner()
    {
        var store=new MemoryStore();var input=new PlaceOrder("NOTEBOOK-01",1);
        foreach(var owner in new[]{"alice","bob"})await store.Insert(Rules.Create(owner,Guid.NewGuid().ToString(),input,Notebook),input,default);
        Assert.Single(await store.Orders("alice",default));Assert.Equal(2,(await store.Orders(null,default)).Count);
    }
    [Fact]
    public async Task Http_checkpoint_enforces_authentication_and_staff_authorization()
    {
        await using var app=ShopApplication.Build([],ServiceKind.Legacy,b=>
        {
            b.Environment.EnvironmentName="Development";
            b.Configuration.AddInMemoryCollection(new Dictionary<string,string?>{{"DemoAuth","true"},{"MemoryStore","true"}});
            b.WebHost.UseUrls("http://127.0.0.1:0");
        });
        await app.StartAsync();using var client=new HttpClient{BaseAddress=new Uri(app.Urls.Single())};
        Assert.Equal(HttpStatusCode.OK,(await client.GetAsync("/health/ready")).StatusCode);
        var configuration=await client.GetAsync("/config.json");configuration.EnsureSuccessStatusCode();
        Assert.True(configuration.Headers.CacheControl?.NoStore);
        Assert.Equal(HttpStatusCode.Unauthorized,(await client.GetAsync("/api/orders")).StatusCode);
        client.DefaultRequestHeaders.Add("X-Demo-User","alice");
        Assert.Equal(HttpStatusCode.Forbidden,(await client.PutAsJsonAsync("/api/products/NOTEBOOK-01",Notebook)).StatusCode);
        client.DefaultRequestHeaders.Add("Idempotency-Key",Guid.NewGuid().ToString());
        var first=await client.PostAsJsonAsync("/api/orders",new{sku="NOTEBOOK-01",quantity=2,owner="bob"});
        first.EnsureSuccessStatusCode();var order=await first.Content.ReadFromJsonAsync<Purchase>();Assert.NotNull(order);
        Assert.Equal("alice",order.Owner); // A body field cannot replace the authenticated subject.
        var repeated=await (await client.PostAsJsonAsync("/api/orders",new PlaceOrder("NOTEBOOK-01",2))).Content.ReadFromJsonAsync<Purchase>();Assert.Equal(order.Id,repeated!.Id);
        client.DefaultRequestHeaders.Remove("X-Demo-User");client.DefaultRequestHeaders.Add("X-Demo-User","bob");
        Assert.Equal(HttpStatusCode.NotFound,(await client.GetAsync($"/api/orders/{order.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await client.PatchAsJsonAsync($"/api/orders/{order.Id}",new StatusChange("Cancelled",1))).StatusCode);
        await app.StopAsync();
    }
    [Fact]
    public void Development_identity_cannot_be_enabled_in_production()
    {
        Assert.Throws<InvalidOperationException>(()=>ShopApplication.Build([],ServiceKind.Legacy,b=>
        {
            b.Environment.EnvironmentName="Production";b.Configuration.AddInMemoryCollection(new Dictionary<string,string?>{{"DemoAuth","true"},{"MemoryStore","true"}});
        }));
    }
    [Fact]
    public async Task Reviewed_description_preserves_newer_price_and_availability()
    {
        await using var app=ShopApplication.Build([],ServiceKind.Legacy,b=>
        {
            b.Environment.EnvironmentName="Development";
            b.Configuration.AddInMemoryCollection(new Dictionary<string,string?>{{"DemoAuth","true"},{"MemoryStore","true"},{"Drafts:Mode","Local"}});
            b.WebHost.UseUrls("http://127.0.0.1:0");
        });
        await app.StartAsync();using var client=new HttpClient{BaseAddress=new Uri(app.Urls.Single())};
        client.DefaultRequestHeaders.Add("X-Demo-User","operator");client.DefaultRequestHeaders.Add("X-Demo-Role","staff");
        (await client.PostAsJsonAsync("/api/products/NOTEBOOK-01/description-draft",new{})).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync("/api/products/NOTEBOOK-01",Notebook with{PriceCents=900,Available=false})).EnsureSuccessStatusCode();
        (await client.PatchAsJsonAsync("/api/products/NOTEBOOK-01",new{description="Reviewed wording",priceCents=1})).EnsureSuccessStatusCode();
        var current=(await client.GetFromJsonAsync<Product>("/api/products/NOTEBOOK-01"))!;
        Assert.Equal(900,current.PriceCents);Assert.False(current.Available);Assert.Equal("Reviewed wording",current.Description);
        Assert.Equal(HttpStatusCode.BadRequest,(await client.PatchAsJsonAsync("/api/products/NOTEBOOK-01",new{})).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await client.PatchAsJsonAsync("/api/products/UNKNOWN",new{description="text"})).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Demo-Role");
        Assert.Equal(HttpStatusCode.Forbidden,(await client.PatchAsJsonAsync("/api/products/NOTEBOOK-01",new{description="text"})).StatusCode);
        await app.StopAsync();
    }
    [Fact]
    public async Task Extracted_orders_use_catalog_and_reconcile_a_retry_after_catalog_stops()
    {
        static void Local(Microsoft.AspNetCore.Builder.WebApplicationBuilder b)
        {
            b.Environment.EnvironmentName="Development";
            b.Configuration.AddInMemoryCollection(new Dictionary<string,string?>{{"DemoAuth","true"},{"MemoryStore","true"},{"Drafts:Mode","Local"}});
            b.WebHost.UseUrls("http://127.0.0.1:0");
        }
        string? observedTrace=null;
        await using var catalog=ShopApplication.Build([],ServiceKind.Catalog,Local);
        catalog.Use(async(context,next)=>{observedTrace=context.Request.Headers["traceparent"].ToString();await next();});
        await catalog.StartAsync();
        await using var orders=ShopApplication.Build([],ServiceKind.Orders,b=>{Local(b);b.Configuration.AddInMemoryCollection(new Dictionary<string,string?>{{"CatalogUrl",catalog.Urls.Single()+"/"}});});await orders.StartAsync();
        using var client=new HttpClient{BaseAddress=new Uri(orders.Urls.Single())};client.DefaultRequestHeaders.Add("X-Demo-User","alice");client.DefaultRequestHeaders.Add("Idempotency-Key",Guid.NewGuid().ToString());
        client.DefaultRequestHeaders.Add("traceparent","00-11111111111111111111111111111111-2222222222222222-01");
        var first=await client.PostAsJsonAsync("/api/orders",new PlaceOrder("NOTEBOOK-01",2));first.EnsureSuccessStatusCode();var original=(await first.Content.ReadFromJsonAsync<Purchase>())!;
        Assert.Equal("11111111111111111111111111111111",first.Headers.GetValues("X-Trace-Id").Single());
        Assert.Contains("11111111111111111111111111111111",observedTrace);
        await catalog.StopAsync();
        var retry=await client.PostAsJsonAsync("/api/orders",new PlaceOrder("NOTEBOOK-01",2));retry.EnsureSuccessStatusCode();var repeated=(await retry.Content.ReadFromJsonAsync<Purchase>())!;
        Assert.Equal(original.Id,repeated.Id);Assert.Equal(500,repeated.TotalCents);
        client.DefaultRequestHeaders.Remove("Idempotency-Key");client.DefaultRequestHeaders.Add("Idempotency-Key",Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.ServiceUnavailable,(await client.PostAsJsonAsync("/api/orders",new PlaceOrder("NOTEBOOK-01",2))).StatusCode);
        await orders.StopAsync();
    }
    [Fact]
    public async Task Draft_double_does_not_change_the_product_or_its_price()
    {
        var product=Notebook;var text=await new LocalDrafts().Draft(product,default);
        Assert.Contains(product.Name,text);Assert.Equal(250,product.PriceCents);Assert.Equal("Paper notebook",product.Description);
        await Assert.ThrowsAsync<BusinessFault>(()=>new DisabledDrafts().Draft(product,default));
    }
    [Theory]
    [InlineData("access","shop-client",false,true)]
    [InlineData("id","shop-client",false,false)]
    [InlineData("access","other-client",false,false)]
    [InlineData("access","shop-client",true,false)]
    public async Task Signed_access_tokens_check_type_client_and_lifetime(string use,string clientId,bool expired,bool allowed)
    {
        using var rsa=RSA.Create(2048);var key=new RsaSecurityKey(rsa){KeyId="local-check"};
        const string issuer="https://issuer.example.invalid";
        var metadata=new OpenIdConnectConfiguration{Issuer=issuer};metadata.SigningKeys.Add(key);
        await using var app=ShopApplication.Build([],ServiceKind.Legacy,b=>
        {
            b.Environment.EnvironmentName="Development";
            b.Configuration.AddInMemoryCollection(new Dictionary<string,string?>{{"MemoryStore","true"},{"Auth:Authority",issuer},{"Auth:ClientId","shop-client"}});
            b.Services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme,o=>o.ConfigurationManager=new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata));
            b.WebHost.UseUrls("http://127.0.0.1:0");
        });
        await app.StartAsync();using var client=new HttpClient{BaseAddress=new Uri(app.Urls.Single())};
        // Development headers are ignored when real bearer authentication is selected.
        client.DefaultRequestHeaders.Add("X-Demo-User","forged");client.DefaultRequestHeaders.Add("X-Demo-Role","staff");
        Assert.Equal(HttpStatusCode.Unauthorized,(await client.GetAsync("/api/orders")).StatusCode);
        var jwt=new JwtSecurityToken(issuer:issuer,claims:[new Claim("sub","alice"),new Claim("client_id",clientId),new Claim("token_use",use)],notBefore:DateTime.UtcNow.AddMinutes(-10),expires:DateTime.UtcNow.AddMinutes(expired?-2:5),signingCredentials:new SigningCredentials(key,SecurityAlgorithms.RsaSha256));
        client.DefaultRequestHeaders.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",new JwtSecurityTokenHandler().WriteToken(jwt));
        Assert.Equal(allowed?HttpStatusCode.OK:HttpStatusCode.Unauthorized,(await client.GetAsync("/api/orders")).StatusCode);
        await app.StopAsync();
    }
    private sealed class DraftFunction(Func<CancellationToken,Task<string>> run) : IDescriptionDrafts
    {
        public Task<string> Draft(Product product,CancellationToken ct)=>run(ct);
    }
    [Fact]
    public async Task Optional_draft_bulkhead_refuses_excess_work_and_releases_after_failure()
    {
        var pending=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);var calls=0;
        using var bounded=new BoundedDrafts(new DraftFunction(_=>Interlocked.Increment(ref calls)==1?pending.Task:Task.FromResult("recovered")),1);
        var first=bounded.Draft(Notebook,default);
        var refused=await Assert.ThrowsAsync<BusinessFault>(()=>bounded.Draft(Notebook,default));Assert.Equal(503,refused.Status);Assert.Equal(1,calls);
        pending.SetException(new HttpRequestException("controlled failure"));await Assert.ThrowsAsync<HttpRequestException>(()=>first);
        Assert.Equal("recovered",await bounded.Draft(Notebook,default));
    }
}
