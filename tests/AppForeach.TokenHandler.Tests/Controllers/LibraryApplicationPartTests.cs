using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Extensions;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace AppForeach.TokenHandler.Tests.Controllers;

public class LibraryApplicationPartTests
{
    // The Web SDK adds every referenced assembly that uses ASP.NET Core as an MVC application part of the host,
    // so a host that calls AddControllers() would route any controller the library contains.
    [Fact]
    public void LibraryAssembly_AsApplicationPart_ExposesNoControllers()
    {
        var partManager = new ApplicationPartManager();
        partManager.ApplicationParts.Add(new AssemblyPart(typeof(TokenHandlerOptions).Assembly));
        partManager.FeatureProviders.Add(new ControllerFeatureProvider());

        var feature = new ControllerFeature();
        partManager.PopulateFeature(feature);

        Assert.Empty(feature.Controllers);
    }
}
