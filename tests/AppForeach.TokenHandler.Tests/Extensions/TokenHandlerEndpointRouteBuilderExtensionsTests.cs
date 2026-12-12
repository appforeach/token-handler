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

        Assert.Equal("/bff/login", FindEndpoint(endpoints, TokenHandlerEndpoints.AuthorizeEndpointName).RoutePattern.RawText);
        Assert.Equal("/bff/signout", FindEndpoint(endpoints, TokenHandlerEndpoints.LogoutEndpointName).RoutePattern.RawText);
        Assert.Equal("/bff/me", FindEndpoint(endpoints, TokenHandlerEndpoints.UserInfoEndpointName).RoutePattern.RawText);
    }

    [Fact]
    public void MapTokenHandlerEndpoints_LoginAndLogoutAllowAnonymous_UserInfoDoesNot()
    {
        var endpoints = MapEndpoints();

        Assert.Equal(3, endpoints.Count);
        Assert.NotNull(FindEndpoint(endpoints, TokenHandlerEndpoints.AuthorizeEndpointName).Metadata.GetMetadata<IAllowAnonymous>());
        Assert.NotNull(FindEndpoint(endpoints, TokenHandlerEndpoints.LogoutEndpointName).Metadata.GetMetadata<IAllowAnonymous>());
        Assert.Null(FindEndpoint(endpoints, TokenHandlerEndpoints.UserInfoEndpointName).Metadata.GetMetadata<IAllowAnonymous>());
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
