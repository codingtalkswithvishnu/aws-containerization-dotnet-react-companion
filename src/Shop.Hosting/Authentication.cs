using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Shop.Hosting;

public sealed class DemoAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logger,UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var user=Request.Headers["X-Demo-User"].ToString();
        if(string.IsNullOrWhiteSpace(user) || user.Length>80)return Task.FromResult(AuthenticateResult.NoResult());
        var claims=new List<Claim>{new("sub",user)};
        if(Request.Headers["X-Demo-Role"]=="staff")claims.Add(new("cognito:groups","staff"));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims,Scheme.Name)),Scheme.Name)));
    }
}
public static class ShopAuthentication
{
    public static bool Staff(ClaimsPrincipal user) => user.FindAll("cognito:groups").Any(c=>c.Value=="staff");
    public static string Subject(ClaimsPrincipal user) => user.FindFirstValue("sub") ?? throw new InvalidOperationException("Missing subject");
    public static void Add(WebApplicationBuilder builder)
    {
        var demo=builder.Configuration.GetValue<bool>("DemoAuth");
        if(demo)
        {
            if(!builder.Environment.IsDevelopment())throw new InvalidOperationException("Demo authentication requires Development environment");
            builder.Services.AddAuthentication("Demo").AddScheme<AuthenticationSchemeOptions,DemoAuthentication>("Demo",_=>{});
        }
        else
        {
            var issuer=builder.Configuration["Auth:Authority"] ?? throw new InvalidOperationException("Auth__Authority is required");
            var client=builder.Configuration["Auth:ClientId"] ?? throw new InvalidOperationException("Auth__ClientId is required");
            if(!issuer.StartsWith("https://",StringComparison.Ordinal))throw new InvalidOperationException("HTTPS issuer required");
            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options=>
            {
                options.Authority=issuer; options.MapInboundClaims=false;
                options.TokenValidationParameters=new TokenValidationParameters{ValidateIssuer=true,ValidIssuer=issuer,ValidateAudience=false,ValidateLifetime=true,RequireExpirationTime=true,RequireSignedTokens=true,ValidAlgorithms=[SecurityAlgorithms.RsaSha256],ClockSkew=TimeSpan.FromSeconds(30)};
                options.Events=new JwtBearerEvents{OnTokenValidated=context=>
                {
                    var principal=context.Principal!;
                    if(principal.FindFirstValue("token_use")!="access" || principal.FindFirstValue("client_id")!=client || string.IsNullOrEmpty(principal.FindFirstValue("sub")))context.Fail("Wrong token type, client or subject");
                    return Task.CompletedTask;
                }};
            });
        }
        builder.Services.AddAuthorization(options=>options.AddPolicy("staff",policy=>policy.RequireAuthenticatedUser().RequireAssertion(context=>Staff(context.User))));
    }
}
