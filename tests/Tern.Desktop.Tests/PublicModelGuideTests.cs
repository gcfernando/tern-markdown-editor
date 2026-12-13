using System.Net;
using System.Net.Http;
using Tern.App.AI;
using Tern.Desktop.Services;

namespace Tern.Desktop.Tests;

public sealed class PublicModelGuideTests
{
    [Fact]
    public async Task Discovery_reads_public_roles_and_levels_only_for_models_available_to_the_account()
    {
        var provider = AIConfig.Current.FindProvider("openai")!;
        var input = new AIConnectionInputs(provider.Id, provider.Protocol, provider.Endpoint, "", "test-key");
        var html = Card("Our most efficient model", "swift", "quicker")
            + Card("Our flagship model", "wise", "deliberate")
            + Card("Other", "excluded", "restricted");
        var api = new Handler(_ => """{"data":[{"id":"swift"},{"id":"wise","reasoning":{"supported_efforts":["account-setting"]}}]}""");
        var guide = new Handler(request =>
        {
            Assert.Equal(provider.PublicModelGuide, request.RequestUri!.AbsoluteUri);
            Assert.Empty(request.Headers);
            return html;
        });
        using var client = new AIConnectionClient(api, guide);
        var discovered = await client.CheckWizardModelsAsync(input, TestContext.Current.CancellationToken);
        Assert.Equal("swift", discovered.RecommendedFastModel);
        Assert.Equal("wise", discovered.RecommendedSmartModel);
        Assert.Equal(["quicker"], discovered.ReasoningChoices["swift"]);
        Assert.Equal(["account-setting"], discovered.ReasoningChoices["wise"]);
        Assert.False(discovered.ReasoningChoices.ContainsKey("excluded"));
        html = "<html></html>";
        var refreshed = await client.CheckWizardModelsAsync(input, TestContext.Current.CancellationToken);
        Assert.Null(refreshed.RecommendedSmartModel);
        Assert.Empty(refreshed.ReasoningChoices["swift"]);
        Assert.Equal(2, guide.Requests);
    }

    private static string Card(string role, string id, string effort) =>
        $"""<span data-catalogue-label="">{role}</span><span data-catalogue-label="">Model ID</span><div><span>{id}</span></div><span data-catalogue-label="">Reasoning</span><div><span>{effort}</span></div><span data-catalogue-label="">Input price</span>""";

    private sealed class Handler(Func<HttpRequestMessage, string> reply) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply(request)) });
        }
    }
}
