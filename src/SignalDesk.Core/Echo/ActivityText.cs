using System.Text.Json;
using SignalDesk.Core.Domain;

namespace SignalDesk.Core.Echo;

/// <summary>Day 11: an activity entry as a plain sentence for the shift log. Null = not part of Echo's work (sign-ins, settings).</summary>
public static class ActivityText
{
    public static string? Sentence(string action, string details)
    {
        JsonElement d = default;
        try { d = JsonDocument.Parse(details).RootElement; } catch (JsonException) { }
        string S(string k) => d.ValueKind == JsonValueKind.Object && d.TryGetProperty(k, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString()! : v.ValueKind == JsonValueKind.Null ? "" : v.ToString() : "";
        int N(string k) => int.TryParse(S(k), out var n) ? n : 0;
        string Channel() => S("channel") switch { "linkedin" => "LinkedIn", "" => "a channel", var c => c };
        return action switch
        {
            ActivityActions.ShiftRun => $"Read the news: {N("itemsNew")} new {(N("itemsNew") == 1 ? "story" : "stories")}{(N("sourcesFailed") > 0 ? $", {N("sourcesFailed")} source{(N("sourcesFailed") == 1 ? "" : "s")} failed" : "")}",
            ActivityActions.TopicsBuilt => "Built topics from the latest news",
            ActivityActions.TopicCardSent => "Sent a topic card to Telegram",
            ActivityActions.TopicNonePassed => $"No topic passed: {N("read")} read, {N("needsLook")} under Needs a look",
            ActivityActions.TopicPicked => "Picked a topic",
            ActivityActions.TopicSkipped => "Skipped a topic",
            ActivityActions.TopicCombined => "Combined two topics",
            ActivityActions.PackBuilt => $"Wrote and checked the drafts{(S("title").Length > 0 ? $" for “{S("title")}”" : "")}{(N("unsupported") > 0 ? $", {N("unsupported")} line{(N("unsupported") == 1 ? "" : "s")} to check" : "")}",
            ActivityActions.PackSent => "Sent the LinkedIn draft to Telegram",
            ActivityActions.PackEdited => $"Edited the {Draft(S("channel"))} draft",
            ActivityActions.PackRewritten => $"Rewrote the {Draft(S("channel"))} draft",
            ActivityActions.PackRestored => $"Restored an earlier {Draft(S("channel"))} draft",
            ActivityActions.PackRegenerated => "Rewrote the whole pack",
            ActivityActions.PackApproved => "Approved the LinkedIn post",
            ActivityActions.PackVideoApproved => "Approved the Short",
            ActivityActions.PackApprovalRequested => "Asked the owner to approve",
            ActivityActions.PackDiscarded => "Discarded a draft",
            ActivityActions.PackBroughtBack => "Brought a discarded draft back",
            ActivityActions.PackScheduled => $"Scheduled a post for {Channel()}",
            ActivityActions.ScheduleCancelled => $"Cancelled the {Channel()} schedule",
            ActivityActions.PackPublished => "Published on LinkedIn",
            ActivityActions.PackPublishFailed => "LinkedIn refused the post",
            ActivityActions.PackYouTubeUploaded => S("extras").Length > 0 ? "Set the Short's thumbnail and playlist on YouTube" : S("byHand").Length > 0 ? "Recorded the Short's YouTube link" : "Uploaded the Short to YouTube",
            ActivityActions.PackYouTubeFailed => "The YouTube upload failed",
            ActivityActions.PackInstagramPublished => "Published the Reel on Instagram",
            ActivityActions.PackInstagramFailed => "The Instagram Reel failed",
            ActivityActions.RenderQueued => "Asked for the Short's voice and face",
            ActivityActions.RenderReady => "Recorded the voice and face",
            ActivityActions.RenderFailed => "Recording the voice or face failed",
            ActivityActions.ComposeReady => "Finished the Short",
            ActivityActions.ComposeFailed => "Editing the Short failed",
            ActivityActions.EchoPaused => "Paused Echo",
            ActivityActions.EchoResumed => "Resumed Echo",
            ActivityActions.EchoStandupSent => "Sent the daily stand-up",
            ActivityActions.EchoReportSent => "Sent the weekly report",
            ActivityActions.EchoTopicsEmailed => "Sent the morning's topics by email",
            ActivityActions.EchoAutoPost => "Planned a LinkedIn post without asking (permission L3)",
            ActivityActions.PackYouTubeDressed => "Set the Short's thumbnail and playlist on YouTube",
            ActivityActions.MetricsRead => $"Read the numbers of {N("posts")} post{(N("posts") == 1 ? "" : "s")}",
            ActivityActions.MetricsLogged => "Logged a post's numbers",
            ActivityActions.WeightsReviewed => S("changed") == "True" || S("changed") == "true" ? "Adjusted the topic scoring to what did well" : "Reviewed the topic scoring, nothing changed",
            ActivityActions.WeightsReset => "Put the topic scoring back to your own weights",
            ActivityActions.WorkspaceAdded => $"Added the workspace {S("name")}",
            ActivityActions.WorkspaceChanged => $"Changed the workspace settings of {S("name")}",
            ActivityActions.UploadAdded => $"Added the video “{S("file")}”",
            ActivityActions.UploadApproved => $"Approved the video “{S("title")}”",
            ActivityActions.UploadPublished => $"Sent the video “{S("title")}” to {Name(S("channel"))}",
            ActivityActions.UploadFailed => $"{Name(S("channel"))} refused the video “{S("title")}”",
            ActivityActions.UploadCancelled => $"Cancelled {Name(S("channel"))} for the video “{S("title")}”",
            ActivityActions.UploadDeleted => $"Removed the video “{S("file")}”",
            _ => null,
        };
    }

    public static bool IsProblem(string action) => action is ActivityActions.PackPublishFailed or ActivityActions.PackYouTubeFailed
        or ActivityActions.PackInstagramFailed or ActivityActions.RenderFailed or ActivityActions.ComposeFailed or ActivityActions.UploadFailed;

    private static string Name(string channel) => Draft(channel) is { Length: > 0 } n ? n : "a channel";

    private static string Draft(string channel) => channel.ToLowerInvariant() switch { "linkedin" => "LinkedIn", "script" => "Short script", "youtube" => "YouTube", "instagram" => "Instagram", _ => "" };
}
