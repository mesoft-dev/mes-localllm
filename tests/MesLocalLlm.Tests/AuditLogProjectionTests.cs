using System.Text.Json;
using MesLocalLlm.Core.DTOs;
using MesLocalLlm.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace MesLocalLlm.Tests;

public class AuditLogProjectionTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [Fact]
    public void AuditLogDto_OmitsMetadataJson_WhenNull()
    {
        var dto = new AuditLogDto(
            Guid.NewGuid(),
            null,
            "SettingsUpdated",
            "Info",
            "admin",
            "Updated settings",
            false,
            null,
            DateTimeOffset.UtcNow);

        var json = JsonSerializer.Serialize(dto, WebJson);

        Assert.DoesNotContain("metadataJson", json);
    }

    [Fact]
    public void AuditLogDto_IncludesMetadataJson_WhenPopulated()
    {
        var dto = new AuditLogDto(
            Guid.NewGuid(),
            null,
            "SettingsUpdated",
            "Info",
            "admin",
            "Updated settings",
            false,
            """{"policy":"LocalOnly"}""",
            DateTimeOffset.UtcNow);

        var json = JsonSerializer.Serialize(dto, WebJson);

        Assert.Contains("metadataJson", json);
        Assert.Contains("LocalOnly", json);
    }

    [Fact]
    public async Task DefaultLogProjection_OmitsLargeMetadataBlobs_AndOptInIncludesThem()
    {
        using var db = new TestDatabase();
        using var ctx = db.CreateContext();
        var largeMetadata = JsonSerializer.Serialize(new
        {
            details = new string('x', 2048),
            source = "unit-test"
        });

        ctx.AuditLogs.Add(new AuditLog
        {
            EventType = "DocumentProcessed",
            Severity = "Info",
            Actor = "admin",
            Message = "Processed sample document",
            DataLeftNetwork = false,
            MetadataJson = largeMetadata,
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        await ctx.SaveChangesAsync();

        var defaultLogs = await ctx.AuditLogs
            .AsNoTracking()
            .Take(100)
            .Select(l => new AuditLogDto(
                l.Id,
                l.DocumentId,
                l.EventType,
                l.Severity,
                l.Actor,
                l.Message,
                l.DataLeftNetwork,
                null,
                l.CreatedAtUtc))
            .ToListAsync();

        var optInLogs = await ctx.AuditLogs
            .AsNoTracking()
            .Take(100)
            .Select(l => new AuditLogDto(
                l.Id,
                l.DocumentId,
                l.EventType,
                l.Severity,
                l.Actor,
                l.Message,
                l.DataLeftNetwork,
                l.MetadataJson,
                l.CreatedAtUtc))
            .ToListAsync();

        var defaultJson = JsonSerializer.Serialize(defaultLogs, WebJson);
        var optInJson = JsonSerializer.Serialize(optInLogs, WebJson);

        Assert.Single(defaultLogs);
        Assert.Null(defaultLogs[0].MetadataJson);
        Assert.DoesNotContain("metadataJson", defaultJson);

        Assert.Single(optInLogs);
        Assert.Equal(largeMetadata, optInLogs[0].MetadataJson);
        Assert.Contains("metadataJson", optInJson);
        Assert.True(defaultJson.Length < optInJson.Length / 4);
    }
}
