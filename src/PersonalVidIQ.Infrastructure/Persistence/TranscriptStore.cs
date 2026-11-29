using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Domain.Entities;

namespace PersonalVidIQ.Infrastructure.Persistence;

/// <summary>Transcript cache shared by every process, keyed by (video id, language). Old rows are removed by the retention purge.</summary>
public sealed class TranscriptStore(
    IDbContextFactory<PersonalVidIQDbContext> contextFactory,
    IOptions<MediaOptions> options,
    TimeProvider timeProvider) : ITranscriptStore
{
    public async Task<Transcript?> GetFreshAsync(string videoId, string language, CancellationToken cancellationToken)
    {
        var cutoff = Cutoff();
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Transcripts.AsNoTracking()
            .Where(t => t.VideoId == videoId && t.Language == language && t.FetchedAtUtc >= cutoff)
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<Transcript?> GetLatestAsync(string videoId, CancellationToken cancellationToken)
    {
        var cutoff = Cutoff();
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Transcripts.AsNoTracking()
            .Where(t => t.VideoId == videoId && t.FetchedAtUtc >= cutoff)
            .OrderByDescending(t => t.FetchedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task SaveAsync(Transcript t, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO transcripts (video_id, language, kind, title, duration_seconds, other_languages, note, segments_json, fetched_at_utc)
            VALUES ({t.VideoId}, {t.Language}, {t.Kind}, {t.Title}, {t.DurationSeconds}, {t.OtherLanguages}, {t.Note}, {t.SegmentsJson}::jsonb, {t.FetchedAtUtc})
            ON CONFLICT (video_id, language) DO UPDATE
            SET kind = EXCLUDED.kind,
                title = EXCLUDED.title,
                duration_seconds = EXCLUDED.duration_seconds,
                other_languages = EXCLUDED.other_languages,
                note = EXCLUDED.note,
                segments_json = EXCLUDED.segments_json,
                fetched_at_utc = EXCLUDED.fetched_at_utc
            """,
            cancellationToken);
    }

    private DateTimeOffset Cutoff() => timeProvider.GetUtcNow().AddDays(-options.Value.TranscriptCacheDays);
}
