using MetaGrow.Api.Models;
using MetaGrow.Api.Services.SoilReports;
using MetaGrow.HistoricalRecommendations.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using ApprovedLibrary = MetaGrow.Api.Tests.SoilReportApprovedHistoricalCaseStoreTests.ApprovedLibrary;
using CompactDatabase = MetaGrow.Api.Tests.SoilReportHistoricalCompactStoreTests.CompactDatabase;

namespace MetaGrow.Api.Tests;

/// <summary>Use only disposable synthetic exports and the isolated relational MetaGrow test context.</summary>
public sealed class SoilKnowledgeTests
{
    [Fact]
    public async Task Verified_import_is_repeatable_and_cache_follows_the_manifest()
    {
        using var file = new CompactDatabase();
        await using var library = await ApprovedLibrary.Create();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var store = new SoilReportHistoricalCaseStore(library.Database, cache, NullLogger<SoilReportHistoricalCaseStore>.Instance);
        Assert.Empty((await store.LoadAsync(default)).Cases);
        var source = await file.Store().LoadAsync(default);
        var import = await HistoricalRecommendationImport.ReadAsync(file.Path, default);
        await import.ApplyAsync(library.Database, default);
        await import.ApplyAsync(library.Database, default);

        var loaded = await store.LoadAsync(default);
        Assert.Equal(source.SourceHash, loaded.SourceHash);
        Assert.Equal(SoilReportHistoricalCaseFormat.Fingerprint(source.Cases),
            SoilReportHistoricalCaseFormat.Fingerprint(loaded.Cases));
        Assert.Same(loaded, await store.LoadAsync(default));
        Assert.Equal(3, await library.Database.Set<SoilKnowledgeProduct>().CountAsync());
        Assert.Empty(library.Database.SoilReportRevisions);
        // A changed manifest must invalidate even a warm cache. A mismatched fingerprint fails closed.
        await library.Database.Set<SoilKnowledgeSource>().ExecuteUpdateAsync(setters =>
            setters.SetProperty(x => x.CaseProductsHash, new string('a', 64)));
        Assert.Empty((await store.LoadAsync(default)).Cases);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.LoadAsync(new CancellationToken(true)));
    }

    [Fact]
    public async Task Different_import_cannot_replace_an_existing_library()
    {
        using var file = new CompactDatabase();
        await using var library = await ApprovedLibrary.Create();
        var first = await HistoricalRecommendationImport.ReadAsync(file.Path, default);
        await first.ApplyAsync(library.Database, default);
        file.Cases[0] = file.Cases[0] with { Crop = "Changed crop" };
        file.Rewrite();
        var second = await HistoricalRecommendationImport.ReadAsync(file.Path, default);
        await Assert.ThrowsAsync<InvalidDataException>(() => second.ApplyAsync(library.Database, default));
        await first.VerifyAsync(library.Database, default);
    }

    [Fact]
    public async Task Readback_mismatch_rolls_back_the_entire_import()
    {
        using var file = new CompactDatabase();
        await using var library = await ApprovedLibrary.Create();
        var import = await HistoricalRecommendationImport.ReadAsync(file.Path, default);
        // Simulate silent corruption after insertion into this in-memory database only.
        await library.Database.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER corrupt_link AFTER INSERT ON SoilKnowledgeProducts
            BEGIN
                UPDATE SoilKnowledgeCases SET Crop = 'wrong crop' WHERE CaseId = NEW.CaseId;
            END;
            """);
        await Assert.ThrowsAsync<InvalidDataException>(() => import.ApplyAsync(library.Database, default));
        Assert.False(await library.Database.Set<SoilKnowledgeSource>().AnyAsync());
        Assert.False(await library.Database.Set<SoilKnowledgeCase>().AnyAsync());
        Assert.False(await library.Database.Set<SoilKnowledgeProduct>().AnyAsync());
    }

    [Fact]
    public async Task Unverified_files_cannot_be_imported()
    {
        using var file = new CompactDatabase();
        file.Execute("UPDATE recommendation_case_products SET product='Different' WHERE product='Lime'");
        await Assert.ThrowsAsync<InvalidDataException>(() => HistoricalRecommendationImport.ReadAsync(file.Path, default));
        file.WriteGraph();
        await Assert.ThrowsAsync<InvalidDataException>(() => HistoricalRecommendationImport.ReadAsync(file.Path, default));
    }
}
