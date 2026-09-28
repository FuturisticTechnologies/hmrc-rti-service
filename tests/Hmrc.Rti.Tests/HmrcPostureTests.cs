using Hmrc.Rti.Api.Infrastructure;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Hmrc.Rti.Tests;

public class HmrcPostureTests
{
    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "t";
        public string ContentRootPath { get; set; } = ".";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    [Fact]
    public void Live_host_outside_production_is_refused_even_when_allowed()
    {
        var o = new HmrcOptions { BaseUrl = "https://api.service.hmrc.gov.uk", AllowLiveSubmission = true };
        Assert.Equal("refused", o.EffectiveMode(new Env("Development")));
    }

    [Fact]
    public void Unconfigured_sandbox_is_simulated()
    {
        Assert.Equal("simulated", new HmrcOptions().EffectiveMode(new Env("Development")));
    }
}
