using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Endpoints;
using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Options.Validators;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Tests.Extensions;

/// <summary>The endpoints <see cref="ConfigurationExtensions.UseTokenHandler"/> maps, read from the route table.</summary>
public class TokenHandlerEndpointMappingTests
{
    [Theory]
    [InlineData("TokenHandler.Login", "/TokenHandler/login", new[] { "GET" })]
    [InlineData("TokenHandler.Logout", "/TokenHandler/logout", new[] { "POST" })]
    [InlineData("TokenHandler.UserInfo", "/TokenHandler/userinfo", new[] { "GET" })]
    public void UseTokenHandler_WithDefaults_MapsEachEndpointUnderTokenHandler(string name, string expectedRoute, string[] expectedMethods)
    {
        var endpoint = FindEndpoint(MapEndpoints(), name);

        Assert.Equal(expectedRoute, endpoint.RoutePattern.RawText);
        Assert.Equal(expectedMethods, endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods);
    }

    [Fact]
    public void UseTokenHandler_WithCustomEndpointOptions_UsesTheirPrefixAndPaths()
    {
        var endpoints = MapEndpoints(options =>
        {
            options.RoutePrefix = "/bff";
            options.LoginPath = "sign-in";
            options.LogoutPath = "signout";
            options.UserInfoPath = "me";
        });

        Assert.Equal("/bff/sign-in", FindEndpoint(endpoints, "TokenHandler[/bff].Login").RoutePattern.RawText);
        Assert.Equal("/bff/signout", FindEndpoint(endpoints, "TokenHandler[/bff].Logout").RoutePattern.RawText);
        Assert.Equal("/bff/me", FindEndpoint(endpoints, "TokenHandler[/bff].UserInfo").RoutePattern.RawText);
    }

    [Fact]
    public void UseTokenHandler_LoginAndLogoutAllowAnonymous_UserInfoRequiresTheSession()
    {
        var endpoints = MapEndpoints();

        Assert.NotNull(FindEndpoint(endpoints, "TokenHandler.Login").Metadata.GetMetadata<IAllowAnonymous>());
        Assert.NotNull(FindEndpoint(endpoints, "TokenHandler.Logout").Metadata.GetMetadata<IAllowAnonymous>());

        var userInfo = FindEndpoint(endpoints, "TokenHandler.UserInfo");
        Assert.Null(userInfo.Metadata.GetMetadata<IAllowAnonymous>());
        Assert.Contains(
            userInfo.Metadata.GetOrderedMetadata<AuthorizationPolicy>(),
            policy => policy.AuthenticationSchemes.SequenceEqual([TokenHandlerSessionDefaults.AuthenticationScheme]));
    }

    [Theory]
    [InlineData("/TokenHandler", "TokenHandler.Logout")]
    [InlineData("/tokenhandler/", "TokenHandler.Logout")]
    [InlineData("/bff", "TokenHandler[/bff].Logout")]
    [InlineData("", "TokenHandler[/].Logout")]
    public void UseTokenHandler_EndpointNamesIncludeTheRoutePrefixUnlessItIsTheDefault(string routePrefix, string expectedName)
    {
        var endpoints = MapEndpoints(options => options.RoutePrefix = routePrefix);

        Assert.NotNull(FindEndpoint(endpoints, expectedName));
    }

    [Theory]
    [InlineData("/TokenHandler/login", new[] { "POST", "PUT", "PATCH", "DELETE", "HEAD" })]
    [InlineData("/TokenHandler/logout", new[] { "GET", "PUT", "PATCH", "DELETE", "HEAD" })]
    [InlineData("/TokenHandler/userinfo", new[] { "POST", "PUT", "PATCH", "DELETE", "HEAD" })]
    public void UseTokenHandler_MapsTheOtherMethodsToAnUnnamedAnonymousEndpoint(string route, string[] otherMethods)
    {
        var notAllowed = Assert.Single(
            MapEndpoints(),
            endpoint => endpoint.RoutePattern.RawText == route && endpoint.Metadata.GetMetadata<IEndpointNameMetadata>() is null);

        Assert.Equal(otherMethods, notAllowed.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods);
        Assert.NotNull(notAllowed.Metadata.GetMetadata<IAllowAnonymous>());
    }

    [Theory]
    [InlineData("login", "login", "userinfo", "TokenHandlerOptions.EndpointOptions.LoginPath and TokenHandlerOptions.EndpointOptions.LogoutPath")]
    [InlineData("logout", "/Logout/", "userinfo", "TokenHandlerOptions.EndpointOptions.LoginPath and TokenHandlerOptions.EndpointOptions.LogoutPath")]
    [InlineData("login", "", "userinfo", "TokenHandlerOptions.EndpointOptions.LogoutPath")]
    [InlineData("login", "logout", " ", "TokenHandlerOptions.EndpointOptions.UserInfoPath")]
    public void UseTokenHandler_WithEmptyOrClashingPaths_Throws(string loginPath, string logoutPath, string userInfoPath, string expectedSettings)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => MapEndpoints(options =>
        {
            options.LoginPath = loginPath;
            options.LogoutPath = logoutPath;
            options.UserInfoPath = userInfoPath;
        }));

        Assert.Contains(expectedSettings, exception.Message);
    }

    [Fact]
    public void UseTokenHandler_WithNullPrefix_Throws()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => MapEndpoints(options => options.RoutePrefix = null!));

        Assert.Contains("TokenHandlerOptions.EndpointOptions.RoutePrefix", exception.Message);
    }

    [Fact]
    public void UseTokenHandler_WithoutRedisConnectionString_ThrowsAtStartup()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddTokenHandler(options => options.ConfigureOidcOptions = oidcOptions =>
        {
            oidcOptions.Authority = "https://idp.test/realms/poc";
            oidcOptions.ClientId = "bff";
            oidcOptions.ClientSecret = "secret";
        });
        using var app = builder.Build();

        var exception = Assert.Throws<OptionsValidationException>(() => app.UseTokenHandler());

        Assert.Contains("Redis:ConnectionString", exception.Message);
    }

    private static RouteEndpoint FindEndpoint(IReadOnlyList<RouteEndpoint> endpoints, string name) =>
        Assert.Single(endpoints, endpoint => endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == name);

    private static List<RouteEndpoint> MapEndpoints(Action<EndpointOptions>? configure = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddSingleton<IValidateOptions<EndpointOptions>, EndpointOptionsValidator>();
        if (configure is not null)
        {
            builder.Services.Configure<TokenHandlerOptions>(options => configure(options.EndpointOptions));
        }
        using var app = builder.Build();

        app.UseTokenHandler();

        return ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .ToList();
    }
}
