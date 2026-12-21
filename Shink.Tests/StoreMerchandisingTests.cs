using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using Shink.Components.Content;
using Shink.Components.Pages;
using Shink.Components.Store;
using Shink.Services;

namespace Shink.Tests;

[TestClass]
public sealed class StoreMerchandisingTests
{
    private sealed class NoPrerenderJs : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => throw new InvalidOperationException();
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args) => throw new InvalidOperationException();
    }

    private static async Task<string> RenderAsync<T>(Dictionary<string, object?> parameters) where T : IComponent
    {
        using var services = new ServiceCollection().AddLogging().AddSingleton<IJSRuntime, NoPrerenderJs>().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<T>(ParameterView.FromDictionary(parameters))).ToHtmlString());
    }

    [TestMethod]
    public async Task StorefrontShowsOneFilterForBothCustomProducts()
    {
        var item = StoreProductCatalog.All.First() with
        {
            CollectionSlug = "custom-speelgoed", CustomCollectionName = "Speelgoed", SortOrder = 10
        };
        var html = await RenderAsync<StoreCatalog>(new()
        {
            ["Products"] = new[] { item, item with { Slug = "ander", SortOrder = 20 } }
        });
        var document = new HtmlParser().ParseDocument(html);
        var filter = document.QuerySelectorAll("input[value=custom-speelgoed]").Single().ParentElement!;
        Assert.AreEqual("Speelgoed", filter.QuerySelector("span")!.TextContent);
        Assert.AreEqual("2", filter.QuerySelector("small")!.TextContent);
        Assert.AreEqual(2, document.QuerySelectorAll("[data-collection=custom-speelgoed]").Length);
    }

    [TestMethod]
    [DataRow("af", "Stoor volgorde", "Skuif A op")]
    [DataRow("en", "Save order", "Move A up")]
    public async Task OrderEditorRendersLocalisedControlsWithBoundaries(string language, string save, string up)
    {
        var item = new AdminOrderEditor.Item(Guid.NewGuid(), "A");
        var html = await RenderAsync<AdminOrderEditor>(new()
        {
            ["Language"] = language,
            ["Title"] = "Order",
            ["Instructions"] = "Drag",
            ["Items"] = new[] { item, new AdminOrderEditor.Item(Guid.NewGuid(), "B", "Off") }
        });
        var document = new HtmlParser().ParseDocument(html);
        Assert.AreEqual(2, document.QuerySelectorAll("li .drag-handle").Length);
        Assert.AreEqual("(Off)", document.QuerySelector("li:last-child small")!.TextContent);
        Assert.AreEqual(language == "af" ? "Sleep A om te skuif" : "Drag A to move",
            document.QuerySelector("li .drag-handle")!.GetAttribute("title"));
        Assert.IsFalse(document.Body!.TextContent.Contains(save));
        Assert.AreEqual(language == "af" ? "Klaar" : "Done", document.QuerySelector(".order-actions button")!.TextContent);
        Assert.AreEqual(up, document.QuerySelector("li:first-child button[disabled]")!.GetAttribute("aria-label"));
        Assert.AreEqual(2, document.QuerySelectorAll("li button[disabled]").Length);
        Assert.AreEqual("2", document.QuerySelector("li:last-child option[selected]")!.TextContent);
    }
}
