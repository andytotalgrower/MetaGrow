using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Azure.Core;
using MetaGrow.Api.Models;
using MetaGrow.Api.Services.ProductReferences;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace MetaGrow.Api.Tests;

public sealed partial class ProductLibraryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crop-guides-").FullName;
    private string Source => Path.Combine(_root, "guides");
    private ProductLibraryStore Store => new(Path.Combine(_root, "library"));
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Guide(string name, params string[] pages)
    {
        Directory.CreateDirectory(Source);
        using var pdf = new PdfDocumentBuilder();
        var font = pdf.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var page in pages) pdf.AddPage(500, 500).AddText(page, 14, new PdfPoint(10, 300), font);
        File.WriteAllBytes(Path.Combine(Source, name), pdf.Build());
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.Parse("2026-12-08T09:00:00Z");
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class Inputs(string _path) : ILibraryInputs
    {
        public bool MailDown { get; set; }
        public List<LibraryNotice> Delivered { get; } = [];
        public Action? ReadingCatalogue { get; set; }
        public List<ReferenceProduct> Products { get; set; } = [new("1", "EV", "Evergrow")];
        public Task<(IProductGuideSource, string)> Connect(LibraryState state, CancellationToken token) =>
            Task.FromResult<(IProductGuideSource, string)>((new LocalGuideSource(_path), _path));
        public Task<List<ReferenceProduct>> Catalogue(CancellationToken token)
        {
            ReadingCatalogue?.Invoke();
            return Task.FromResult(Products);
        }
        public Task Notify(LibraryNotice notice, CancellationToken token)
        {
            if (MailDown) throw new IOException("Simulated mail outage");
            Delivered.Add(notice);
            return Task.CompletedTask;
        }
    }

    private sealed class Host(string _path) : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "Product library tests";
        public string ContentRootPath { get; set; } = _path;
        public string WebRootPath { get; set; } = _path;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }

    private ProductLibraryService Service(Inputs inputs, Clock clock) => new(Store, inputs, new(),
        new Host(AppContext.BaseDirectory), clock, NullLogger<ProductLibraryService>.Instance);

    [Fact]
    public async Task Status_follows_a_retry_from_queue_to_completion_for_an_independent_reader()
    {
        Guide("Cane.pdf", "Cane guide");
        var api = new MetaGrow.Api.Controllers.ProductReferencesController(Store, new(), null!, null!);
        var state = Store.State();
        state.Problem = "Previous failure";
        Store.Save(state);
        await api.Queue(new(), default);
        Assert.True(api.Status().Progress?.IsQueued);
        ProductLibraryStatus? running = null;
        // Read through a separate store while the worker holds the write lease.
        await Service(new Inputs(Source) { ReadingCatalogue = () => running = api.Status() }, new Clock()).Tick(default);
        Assert.Contains("catalogue", running?.Progress?.Message);
        Assert.False(running!.Progress!.IsQueued);
        var finished = api.Status();
        Assert.Null(finished.Progress);
        Assert.Null(finished.Problem);
        Assert.Equal(1, finished.Guides);
        Assert.NotNull(finished.LastGoodUtc);
    }

    [Fact]
    public async Task Indexing_reports_real_counts_for_each_guide()
    {
        Guide("A.pdf", "First guide");
        Guide("B.pdf", "Second guide");
        var updates = new List<ProductLibrarySyncProgress>();
        await ProductLibrarySync.Publish(Store, Store.State(), new LocalGuideSource(Source), Source, [], [],
            new Clock().Now, default, updates.Add);
        var indexed = updates.Where(p => p.Message.Contains("indexing")).ToList();
        Assert.Equal([0, 1, 2], indexed.Select(p => p.Processed).ToArray());
        Assert.All(indexed, p => Assert.Equal(2, p.Total));
    }

    [Fact]
    public async Task First_sync_publishes_guides_when_loose_directions_were_omitted_from_deployment()
    {
        // A working guide source and a new library should suffice on an API host without a ProductReferences folder.
        Guide("Cane.pdf", "Cane guide");
        var service = new ProductLibraryService(Store, new Inputs(Source), new(), new Host(_root),
            new Clock(), NullLogger<ProductLibraryService>.Instance);
        await service.Tick(default);
        var state = Store.State();
        Assert.Null(state.Problem);
        var edition = Store.Edition(state.Edition)!;
        Assert.Equal("Cane.pdf", Assert.Single(edition.Guides).Name);
        Assert.Contains(edition.Directions, d => d.Product == "Evergrow" && d.Timing == "Planting");
    }

    [Fact]
    public async Task Admin_edits_publish_immediately_and_survive_restart_and_packaged_changes()
    {
        Guide("Cane.pdf", "Guide text");
        var clock = new Clock();
        var inputs = new Inputs(Source);
        await Service(inputs, clock).Tick(default);
        var initial = Store.State();
        var library = Store.Edition(initial.Edition)!;
        var original = library.Directions.First();
        var renamed = original with { Timing = "Revised timing", Instruction = "Updated wording", Source = "Agronomist note" };
        var added = new ProductDirection(" New product ", "Cane", "Planting", "Direction for the new product", "Agronomist");
        ProductLibraryDirections.Save(Store, new(initial.Edition, original, renamed), clock.Now.AddMinutes(1));
        var edited = Store.State().Edition!;
        ProductLibraryDirections.Save(Store, new(edited, null, added), clock.Now.AddMinutes(2));
        var saved = Store.State();
        var addition = added with { Product = "New product" };
        Assert.NotEqual(initial.Edition, edited);
        Assert.NotEqual(edited, saved.Edition);
        Assert.Contains(original, Store.Search(null, initial.Edition).Directions);
        Assert.Contains(renamed, Store.Search(null, edited).Directions);
        Assert.DoesNotContain(addition, Store.Search(null, edited).Directions);
        Assert.Equal(addition, Assert.Single(Store.Search("New product", null).Directions));
        Assert.Equal(library.Guides, Store.Edition(saved.Edition)!.Guides);
        Assert.Equal(library.Products, Store.Edition(saved.Edition)!.Products);
        Assert.Equal(initial.LastGood, saved.LastGood);
        Assert.Equal(initial.NextAttempt, saved.NextAttempt);

        clock.Now = saved.NextAttempt;
        await Service(inputs, clock).Tick(default);
        Assert.Equal(saved.Edition, Store.State().Edition);
        // A future release can update other defaults, but cannot reintroduce a renamed rule or replace an admin addition.
        var untouched = library.Directions[1] with { Instruction = "Updated packaged rule" };
        var packaged = new List<ProductDirection> { original, untouched, addition with { Instruction = "Conflicting packaged instruction" } };
        var merged = ProductLibraryDirections.Merge(packaged, Store.Edition(saved.Edition), Store.State().ManagedDirectionKeys);
        Assert.Equal([renamed, untouched, addition], merged);
    }

    [Fact]
    public void Empty_library_can_be_edited_and_conflicts_or_invalid_input_never_publish()
    {
        var now = DateTimeOffset.UtcNow;
        var row = new ProductDirection("Example", "Crop", "Planting", "Instruction", "Reference");
        ProductLibraryDirections.Save(Store, new(null, null, row), now);
        var edition = Store.State().Edition!;
        Assert.Throws<InvalidOperationException>(() => ProductLibraryDirections.Save(Store, new(null, null, row), now));
        Assert.Throws<ArgumentException>(() => ProductLibraryDirections.Save(Store, new(edition, null, row with { Crop = " crop " }), now));
        Assert.Throws<ArgumentException>(() => ProductLibraryDirections.Save(Store, new(edition, row, row with { Source = " " }), now));
        Assert.Throws<InvalidOperationException>(() => ProductLibraryDirections.Save(Store, new(edition, row with { Timing = "Unknown" }, row), now));
        ProductLibraryDirections.Save(Store, new(edition, row, row), now);
        using (Store.Lock())
            Assert.Throws<IOException>(() => ProductLibraryDirections.Save(Store, new(edition, row, row with { Source = "Updated" }), now));
        Assert.Equal(edition, Store.State().Edition);
        Assert.Equal(row, Assert.Single(Store.Search(null, null).Directions));
        var endpoint = typeof(MetaGrow.Api.Controllers.ProductReferencesController).GetMethod("SaveDirection")!;
        var roles = Assert.Single(endpoint.GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), false)
            .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>()).Roles;
        Assert.Equal(ApiModels.MetaGrow.MetaGrowRoles.Admin, roles);
    }

    [Fact]
    public async Task Missing_folder_preserves_search_and_queues_one_failure_and_recovery_across_restart()
    {
        Guide("Cane.pdf", "Cover", "Evergrow at planting");
        var clock = new Clock();
        var inputs = new Inputs(Source);
        await Service(inputs, clock).Tick(default);
        var good = Store.State();
        Assert.Equal(DateTimeOffset.Parse("2026-12-08T16:00:00Z"), good.NextAttempt);
        Assert.Equal(2, Assert.Single(Store.Search("planting", null).Matches).Page);
        Assert.Contains(Store.Search("Evergrow", null).Directions, d => d.Timing == "Planting");
        Assert.Single(Store.Search("Evergrow", null).Products);

        Directory.Move(Source, Source + "-moved");
        clock.Now = good.NextAttempt;
        inputs.MailDown = true;
        await Assert.ThrowsAsync<IOException>(() => Service(inputs, clock).Tick(default));
        Assert.Single(Store.State().Notices);
        Assert.Null(Store.State().Progress);
        Assert.Contains("importing guides from the synced folder", Store.State().Problem);
        Assert.Equal(good.Edition, Store.State().Edition);
        Assert.Equal(good.LastGood, Store.State().LastGood);
        Assert.Equal(2, Assert.Single(Store.Search("planting", null).Matches).Page);
        clock.Now = Store.State().NextAttempt;
        inputs.MailDown = false;
        await Service(inputs, clock).Tick(default);
        Assert.False(Assert.Single(inputs.Delivered).Recovered);
        Directory.Move(Source + "-moved", Source);
        clock.Now = Store.State().NextAttempt;
        await Service(inputs, clock).Tick(default);
        await Service(inputs, clock).Tick(default);
        Assert.Equal([false, true], inputs.Delivered.Select(n => n.Recovered).ToArray());
        Assert.Null(Store.State().Problem);
        Assert.Equal(good.Edition, Store.State().Edition);
    }

    [Fact]
    public async Task New_products_and_instructions_create_new_editions_and_removals_need_matching_approval()
    {
        Guide("First.pdf", "Old direction");
        Guide("Second.pdf", "Different content");
        var clock = new Clock();
        var inputs = new Inputs(Source);
        await Service(inputs, clock).Tick(default);
        var initial = Store.State().Edition!;
        Guide("First.pdf", "Replacement direction");
        inputs.Products.Add(new("2", "NEW", "New product"));
        clock.Now = Store.State().NextAttempt;
        await Service(inputs, clock).Tick(default);
        var changed = Store.State().Edition;
        Assert.NotEqual(initial, changed);
        Assert.Single(Store.Search("old direction", initial).Matches);
        Assert.Empty(Store.Search("old direction", null).Matches);
        Assert.Single(Store.Search("new product", null).Products);
        File.Delete(Path.Combine(Source, "Second.pdf"));
        clock.Now = Store.State().NextAttempt;
        await Service(inputs, clock).Tick(default);
        var awaiting = Store.State();
        Assert.Equal(changed, awaiting.Edition);
        Assert.Single(awaiting.MissingGuides);
        Assert.NotNull(awaiting.PendingInventory);
        awaiting.AcceptedInventory = awaiting.PendingInventory;
        Store.Save(awaiting);
        // Changed bytes invalidate earlier approval even if the missing filenames are identical.
        Guide("First.pdf", "Later replacement");
        clock.Now = awaiting.NextAttempt;
        await Service(inputs, clock).Tick(default);
        var revised = Store.State();
        Assert.NotEqual(awaiting.PendingInventory, revised.PendingInventory);
        Assert.Equal(changed, revised.Edition);
        revised.AcceptedInventory = revised.PendingInventory;
        Store.Save(revised);
        clock.Now = revised.NextAttempt;
        await Service(inputs, clock).Tick(default);
        Assert.Single(Store.Search(null, null).Matches);
        Assert.Equal(2, Store.Search(null, initial).Matches.Count);
    }

    private sealed class Credential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => new("test", DateTimeOffset.MaxValue);
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    [Fact]
    public async Task Empty_folder_or_invalid_pdf_keeps_the_archived_original()
    {
        Guide("Crop.pdf", "Original instructions");
        var inputs = new Inputs(Source);
        var clock = new Clock();
        await Service(inputs, clock).Tick(default);
        var good = Store.State();
        var original = Assert.Single(Store.Search("original", null).Matches).Guide;
        File.Delete(Path.Combine(Source, "Crop.pdf"));
        clock.Now = good.NextAttempt;
        await Service(inputs, clock).Tick(default);
        Assert.Contains("No PDF guides", Store.State().Problem);
        File.WriteAllText(Path.Combine(Source, "Crop.pdf"), "Interrupted PDF download");
        clock.Now = Store.State().NextAttempt;
        await Service(inputs, clock).Tick(default);
        Assert.NotNull(Store.State().Problem);
        Assert.Equal(good.Edition, Store.State().Edition);
        Assert.Equal(good.LastGood, Store.State().LastGood);
        Assert.True(File.Exists(Store.PdfFile(original.Hash)));
        Assert.False(Assert.Single(inputs.Delivered).Recovered);
    }

    [Fact]
    public async Task Reorganised_document_library_is_resolved_by_url_even_after_drive_pagination()
    {
        using var client = new HttpClient(new Handler(request =>
        {
            var json = request.RequestUri!.AbsoluteUri switch
            {
                var s when s.Contains("sites/metagenaus.sharepoint.com:/sites/Sales") => """{"id":"sales"}""",
                var s when s.Contains("drives/newdrive/root:/Crop%20guides") => """{"id":"guides","parentReference":{"driveId":"newdrive"},"folder":{}}""",
                var s when s.Contains("page=2") => """{"value":[{"id":"newdrive","webUrl":"https://metagenaus.sharepoint.com/sites/Sales/Resources"}]}""",
                var s when s.Contains("sites/sales/drives") => """{"value":[],"@odata.nextLink":"https://graph.microsoft.com/v1.0/sites/sales/drives?page=2"}""",
                _ => throw new InvalidOperationException("Unexpected test request.")
            };
            return new(HttpStatusCode.OK) { Content = new StringContent(json) };
        }));
        var connection = await GraphGuideSource.Resolve(client, new Credential(), "https://metagenaus.sharepoint.com/sites/Sales/Resources/Crop%20guides", default);
        Assert.Equal(new ProductLibraryReconnect("newdrive", "guides"), connection);
    }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> _respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_respond(request));
    }

    [Fact]
    public async Task Sales_folder_link_resolves_then_pages_and_downloads_without_forwarding_bearer()
    {
        const string graph = "https://graph.microsoft.com/v1.0/drives/d/items/";
        var visited = new List<string>();
        using var client = new HttpClient(new Handler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            visited.Add(url);
            if (url == "https://download.example/guide")
            {
                Assert.Null(request.Headers.Authorization);
                return new(HttpStatusCode.OK) { Content = new StringContent("PDF body") };
            }
            Assert.Equal(new AuthenticationHeaderValue("Bearer", "test"), request.Headers.Authorization);
            if (url.Contains("/content")) return new(HttpStatusCode.Found) { Headers = { Location = new("https://download.example/guide") } };
            var json = url switch
            {
                var s when s.Contains("sites/metagenaus.sharepoint.com:/sites/Sales") => """{"id":"sales"}""",
                var s when s.Contains("drive/root:/Marketing%20Toolkit/01%20Resources%20By%20Crop") => """{"id":"root","parentReference":{"driveId":"d"},"folder":{}}""",
                var s when s.Contains("page=2") => """{"value":[{"id":"f","name":"Cane.pdf","file":{},"size":8,"eTag":"version"}]}""",
                var s when s.StartsWith(graph + "root/children") => """{"value":[],"@odata.nextLink":"https://graph.microsoft.com/v1.0/drives/d/items/root/children?page=2"}""",
                _ => throw new InvalidOperationException("Unexpected test request " + url)
            };
            return new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }));
        var cred = new Credential();
        var ids = await GraphGuideSource.Resolve(client, cred, "https://metagenaus.sharepoint.com/sites/Sales/Shared%20Documents/Forms/AllItems.aspx?id=%2Fsites%2FSales%2FShared%20Documents%2FMarketing%20Toolkit%2F01%20Resources%20By%20Crop", default);
        var source = new GraphGuideSource(client, cred, ids);
        var file = Assert.Single(await source.List(default));
        using var body = new MemoryStream();
        await source.Download(file, body, default);
        Assert.Equal(8, body.Length);
        Assert.Equal(6, visited.Count);
    }
}
