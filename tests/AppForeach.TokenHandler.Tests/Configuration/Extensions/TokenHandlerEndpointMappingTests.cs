using AppForeach.TokenHandler.Authentication;
using AppForeach.TokenHandler.Configuration.Extensions;
using AppForeach.TokenHandler.Configuration.Options;
using AppForeach.TokenHandler.UserInfo;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;

namespace AppForeach.TokenHandler.Tests.Configuration.Extensions;

/// <summary>The endpoints <see cref="ConfigurationExtensions.UseTokenHandler"/> maps, read from the route table.</summary>
public class TokenHandlerEndpointMappingTests
{
    [Theory]
    [InlineData("TokenHandler.login", "/TokenHandler/login", new[] { "GET" })]
    [InlineData("TokenHandler.logout", "/TokenHandler/logout", new[] { "POST" })]
    [InlineData("TokenHandler.userinfo", "/TokenHandler/userinfo", new[] { "GET" })]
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

        Assert.Equal("/bff/sign-in", FindEndpoint(endpoints, "bff.sign-in").RoutePattern.RawText);
        Assert.Equal("/bff/signout", FindEndpoint(endpoints, "bff.signout").RoutePattern.RawText);
        Assert.Equal("/bff/me", FindEndpoint(endpoints, "bff.me").RoutePattern.RawText);
    }

    [Fact]
    public void UseTokenHandler_EndpointNamesTrimOuterPathSlashes()
    {
        var endpoints = MapEndpoints(options => options.LogoutPath = "/signed-out/");

        Assert.NotNull(FindEndpoint(endpoints, "TokenHandler.signed-out"));
    }

    [Fact]
    public void UseTokenHandler_LoginAndLogoutAllowAnonymous_UserInfoRequiresTheSession()
    {
        var endpoints = MapEndpoints();

        Assert.NotNull(FindEndpoint(endpoints, "TokenHandler.login").Metadata.GetMetadata<IAllowAnonymous>());
        Assert.NotNull(FindEndpoint(endpoints, "TokenHandler.logout").Metadata.GetMetadata<IAllowAnonymous>());

        var userInfo = FindEndpoint(endpoints, "TokenHandler.userinfo");
        Assert.Null(userInfo.Metadata.GetMetadata<IAllowAnonymous>());
        Assert.Contains(
            userInfo.Metadata.GetOrderedMetadata<AuthorizationPolicy>(),
            policy => policy.AuthenticationSchemes.SequenceEqual([Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme]));
    }

    [Fact]
    public async Task UseTokenHandler_ResolvesEndpointServicesFromTheRequestProvider()
    {
        var endpoints = MapEndpoints();
        var login = new Mock<ILoginService>();
        var logout = new Mock<ILogoutService>();
        var userInfo = new Mock<IUserInfoService>();
        login.Setup(service => service.LoginAsync(It.IsAny<HttpContext>()))
            .ReturnsAsync(TypedResults.NoContent());
        logout.Setup(service => service.LogoutAsync(It.IsAny<HttpContext>()))
            .ReturnsAsync(TypedResults.NoContent());
        userInfo.Setup(service => service.GetUserInfoAsync(It.IsAny<HttpContext>()))
            .ReturnsAsync(TypedResults.NoContent());

        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        using var services = serviceCollection
            .AddSingleton(login.Object)
            .AddSingleton(logout.Object)
            .AddSingleton(userInfo.Object)
            .BuildServiceProvider();

        foreach (var endpointName in new[] { "TokenHandler.login", "TokenHandler.logout", "TokenHandler.userinfo" })
        {
            var context = new DefaultHttpContext { RequestServices = services };
            if (endpointName == "TokenHandler.login")
                context.Request.QueryString = new QueryString("?returnUrl=%2Fhome");

            await FindEndpoint(endpoints, endpointName).RequestDelegate!(context);
        }

        login.Verify(service => service.LoginAsync(It.IsAny<HttpContext>()), Times.Once);
        logout.Verify(service => service.LogoutAsync(It.IsAny<HttpContext>()), Times.Once);
        userInfo.Verify(service => service.GetUserInfoAsync(It.IsAny<HttpContext>()), Times.Once);
    }

    [Theory]
    [InlineData("/TokenHandler", "TokenHandler.logout")]
    [InlineData("/tokenhandler/", "tokenhandler.logout")]
    [InlineData("/bff", "bff.logout")]
    [InlineData("", ".logout")]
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
        var exception = Assert.Throws<OptionsValidationException>(() => MapEndpoints(options =>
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
        var exception = Assert.Throws<OptionsValidationException>(() => MapEndpoints(options => options.RoutePrefix = null!));

        Assert.Contains("TokenHandlerOptions.EndpointOptions.RoutePrefix", exception.Message);
    }

    [Fact]
    public void UseTokenHandler_WithoutRedisConnectionString_ThrowsAtStartup()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddTokenHandler(options =>
        {
            options.ConfigureOidcOptions = oidcOptions =>
            {
                oidcOptions.Authority = "https://idp.test/realms/poc";
                oidcOptions.ClientId = "bff";
                oidcOptions.ClientSecret = "secret";
            };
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
        builder.Services.AddTokenHandler(tokenOptions =>
        {
            tokenOptions.CacheOptions.RedisConnectionString = "redis.example:6379";
            tokenOptions.ConfigureOidcOptions = oidcOptions =>
            {
                oidcOptions.Authority = "https://idp.test/realms/test";
                oidcOptions.ClientId = "test-client";
                oidcOptions.ClientSecret = "test-secret";
            };
            configure?.Invoke(tokenOptions.EndpointOptions);
        });
        using var app = builder.Build();

        app.UseTokenHandler();

        return ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .ToList();
    }
}
