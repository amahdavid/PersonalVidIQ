using System.ComponentModel;
using ModelContextProtocol.Server;
using PersonalVidIQ.Application.DTOs.Analysis;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.Mcp.Tools;

[McpServerToolType]
public sealed class EarningsTools(IEarningsService earnings)
{
    [McpServerTool(Name = "estimate_earnings", Title = "Estimate earnings", ReadOnly = true, OpenWorld = true)]
    [Description("Rough ad-revenue range (USD) from views × RPM assumptions: for a video (lifetime and per month), a raw view count, or a channel's last-30-days view growth from stored snapshots. " +
                 "Default RPM: long-form 1-5, Shorts 0.02-0.10 per 1,000 views (configurable or per call). An estimate, not YouTube revenue data. " +
                 "0-1 quota units (about 3 for a channel with little stored data).")]
    public Task<EarningsReport> EstimateEarnings(
        [Description("A video id or URL. Give exactly one of video, views or channel.")] string? video = null,
        [Description("A raw view count to price. Give exactly one of video, views or channel.")] long? views = null,
        [Description("A channel id, @handle or URL: monthly estimate from its stored total-views growth. Give exactly one of video, views or channel.")] string? channel = null,
        [Description("Lowest RPM (USD per 1,000 views). Give both rpmLow and rpmHigh, or neither; applies as-is.")] double? rpmLow = null,
        [Description("Highest RPM (USD per 1,000 views). Give both rpmLow and rpmHigh, or neither.")] double? rpmHigh = null,
        [Description("For views only: short or long_form, choosing the default RPM range. Default long_form.")] string? format = null,
        CancellationToken cancellationToken = default) =>
        ToolGuard.Run(() => earnings.EstimateAsync(
            new EarningsQuery(video, views, channel, rpmLow, rpmHigh,
                string.IsNullOrWhiteSpace(format) ? null : ToolGuard.ParseEnum(format, VideoFormat.LongForm, "format")),
            cancellationToken));
}
