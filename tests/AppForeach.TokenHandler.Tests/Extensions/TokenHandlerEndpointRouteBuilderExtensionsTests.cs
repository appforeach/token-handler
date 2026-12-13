using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Endpoints;
using AppForeach.TokenHandler.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;

namespace AppForeach.TokenHandler.Tests.Extensions;

public class TokenHandlerEndpointRouteBuilderExtensionsTests
{
    [Theory]
    [InlineData(TokenHandlerEndpoints.AuthorizeEndpointName, "/TokenHandler/authorize", new[] { "GET" })]
    [InlineData(TokenHandlerEndpoints.LogoutEndpointName, "/TokenHandler/logout", new[] { "GET", "POST" })]
    [InlineData(TokenHandlerEndpoints.UserInfoEndpointName, "/TokenHandler/userinfo", new[] { "GET" })]
    public void MapTokenHandlerEndpoints_WithDefaults_MapsEachEndpointUnderTokenHandler(string name, string expectedRoute, string[] expectedMethods)
    {
        var endpoint = FindEndpoint(MapEndpoints(), name);

        Assert.Equal(expectedRoute, endpoint.RoutePattern.RawText);
        Assert.Equal(expectedMethods, endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods);
    }

    [Fact]
    public void MapTokenHandlerEndpoints_WithCustomOptions_UsesTheirPrefixAndPaths()
    {
        var endpoints = MapEndpoints(options =>
        {
            options.RoutePrefix = "/bff";
            options.AuthorizePath = "login";
            options.LogoutPath = "signout";
            options.UserInfoPath = "me";
        });

        Assert.Equal("/bff/login", FindEndpoint(endpoints, "TokenHandler[/bff].Authorize").RoutePattern.RawText);
        Assert.Equal("/bff/signout", FindEndpoint(endpoints, "TokenHandler[/bff].Logout").RoutePattern.RawText);
        Assert.Equal("/bff/me", FindEndpoint(endpoints, "TokenHandler[/bff].UserInfo").RoutePattern.RawText);
    }

    [Fact]
    public void MapTokenHandlerEndpoints_LoginAndLogoutAllowAnonymous_UserInfoRequiresTheSession()
    {
        var endpoints = MapEndpoints();

        Assert.NotNull(FindEndpoint(endpoints, TokenHandlerEndpoints.AuthorizeEndpointName).Metadata.GetMetadata<IAllowAnonymous>());
        Assert.NotNull(FindEndpoint(endpoints, TokenHandlerEndpoints.LogoutEndpointName).Metadata.GetMetadata<IAllowAnonymous>());

        var userInfo = FindEndpoint(endpoints, TokenHandlerEndpoints.UserInfoEndpointName);
        Assert.Null(userInfo.Metadata.GetMetadata<IAllowAnonymous>());
        Assert.Contains(
            userInfo.Metadata.GetOrderedMetadata<AuthorizationPolicy>(),
            policy => policy.AuthenticationSchemes.SequenceEqual([TokenHandlerSessionDefaults.AuthenticationScheme]));
    }

    [Theory]
    [InlineData("/TokenHandler/authorize", new[] { "POST", "PUT", "PATCH", "DELETE", "HEAD" })]
    [InlineData("/TokenHandler/logout", new[] { "PUT", "PATCH", "DELETE", "HEAD" })]
    [InlineData("/TokenHandler/userinfo", new[] { "POST", "PUT", "PATCH", "DELETE", "HEAD" })]
    public void MapTokenHandlerEndpoints_MapsTheOtherMethodsToAnUnnamedAnonymousEndpoint(string route, string[] otherMethods)
    {
        var notAllowed = Assert.Single(
            MapEndpoints(),
            endpoint => endpoint.RoutePattern.RawText == route && endpoint.Metadata.GetMetadata<IEndpointNameMetadata>() is null);

        Assert.Equal(otherMethods, notAllowed.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods);
        Assert.NotNull(notAllowed.Metadata.GetMetadata<IAllowAnonymous>());
    }

    [Fact]
    public void MapTokenHandlerEndpoints_MappedUnderTwoPrefixes_GivesEveryEndpointAUniqueName()
    {
        using var app = WebApplication.CreateSlimBuilder().Build();

        app.MapTokenHandlerEndpoints();
        app.MapTokenHandlerEndpoints(options => options.RoutePrefix = "/bff");

        var names = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .Select(endpoint => endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName)
            .OfType<string>()
            .ToList();
        Assert.Equal(6, names.Count);
        Assert.Equal(names.Count, names.Distinct().Count());
    }

    [Theory]
    [InlineData("authorize", "authorize", "userinfo")]
    [InlineData("logout", "/Logout/", "userinfo")]
    [InlineData("authorize", "", "userinfo")]
    [InlineData("authorize", "logout", " ")]
    public void MapTokenHandlerEndpoints_WithEmptyOrClashingPaths_Throws(string authorizePath, string logoutPath, string userInfoPath)
    {
        using var app = WebApplication.CreateSlimBuilder().Build();

        Assert.Throws<ArgumentException>(() => app.MapTokenHandlerEndpoints(options =>
        {
            options.AuthorizePath = authorizePath;
            options.LogoutPath = logoutPath;
            options.UserInfoPath = userInfoPath;
        }));
    }

    [Fact]
    public void MapTokenHandlerEndpoints_WithNullPrefix_Throws()
    {
        using var app = WebApplication.CreateSlimBuilder().Build();

        Assert.Throws<ArgumentException>(() => app.MapTokenHandlerEndpoints(options => options.RoutePrefix = null!));
    }

    [Fact]
    // Metadata only; TokenHandlerPipelineTests checks that it is enforced on requests.
    public void MapTokenHandlerEndpoints_AuthorizationAddedToGroup_LandsOnUserInfoOnly()
    {
        var endpoints = MapEndpoints(group: group => group.RequireAuthorization("bff-user"));

        var userInfo = FindEndpoint(endpoints, TokenHandlerEndpoints.UserInfoEndpointName);
        Assert.Null(userInfo.Metadata.GetMetadata<IAllowAnonymous>());
        Assert.Contains(userInfo.Metadata.GetOrderedMetadata<IAuthorizeData>(), data => data.Policy == "bff-user");

        // AllowAnonymous wins over the group's policy, so login and logout stay reachable.
        Assert.NotNull(FindEndpoint(endpoints, TokenHandlerEndpoints.AuthorizeEndpointName).Metadata.GetMetadata<IAllowAnonymous>());
        Assert.NotNull(FindEndpoint(endpoints, TokenHandlerEndpoints.LogoutEndpointName).Metadata.GetMetadata<IAllowAnonymous>());
    }

    private static RouteEndpoint FindEndpoint(IReadOnlyList<RouteEndpoint> endpoints, string name) =>
        Assert.Single(endpoints, endpoint => endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == name);

    private static List<RouteEndpoint> MapEndpoints(Action<TokenHandlerEndpointOptions>? configure = null, Action<RouteGroupBuilder>? group = null)
    {
        using var app = WebApplication.CreateSlimBuilder().Build();

        var routeGroup = app.MapTokenHandlerEndpoints(configure);
        group?.Invoke(routeGroup);

        return ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .ToList();
    }
}
