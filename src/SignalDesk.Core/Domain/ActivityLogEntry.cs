namespace SignalDesk.Core.Domain;

/// <summary>Everything a person or Echo does, for the audit trail and (later) Echo's shift log.</summary>
public sealed class ActivityLogEntry
{
    public long Id { get; set; }
    /// <summary>Null for actions outside a workspace, such as signing in.</summary>
    public Guid? WorkspaceId { get; set; }
    /// <summary>A user id, "echo", or "anonymous".</summary>
    public required string Actor { get; set; }
    public required string Action { get; set; }
    /// <summary>JSON object with extra detail.</summary>
    public string Details { get; set; } = "{}";
    public string? RequestId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public static class ActivityActions
{
    public const string LoginSucceeded = "auth.login";
    public const string LoginFailed = "auth.login_failed";
    public const string WorkspaceAdded = "workspace.added";
    public const string WorkspaceChanged = "workspace.changed";
    public const string BrandProfileSaved = "brand_profile.saved";
    public const string TestEmailSent = "email.test_sent";
    public const string ShiftRun = "shift.run";
    public const string SourceAdded = "source.added";
    public const string SourceChanged = "source.changed";
    public const string SourceDeleted = "source.deleted";
    public const string TopicsBuilt = "topics.built";
    public const string TopicCardSent = "topic.card_sent";
    public const string TopicNonePassed = "topics.none_passed";
    public const string TopicPicked = "topic.picked";
    public const string TopicSkipped = "topic.skipped";
    public const string TopicCombined = "topic.combined";
    public const string TopicSettingsSaved = "topic_settings.saved";
    public const string TelegramRejected = "telegram.rejected";
    public const string PackBuilt = "pack.built";
    public const string PackEdited = "pack.edited";
    public const string PackRegenerated = "pack.regenerated";
    public const string PackApproved = "pack.approved";
    public const string PackPublished = "pack.published";
    public const string PackPublishFailed = "pack.publish_failed";
    public const string PackSent = "pack.sent";
    public const string ChannelConnected = "channel.connected";
    public const string ChannelDisconnected = "channel.disconnected";
    public const string ContentSettingsSaved = "content_settings.saved";
    public const string RenderQueued = "render.queued";
    public const string RenderReady = "render.ready";
    public const string RenderFailed = "render.failed";
    public const string PresenterSaved = "presenter.saved";
    public const string ComposeReady = "compose.ready";
    public const string ComposeFailed = "compose.failed";
    public const string PackRewritten = "pack.rewritten";
    public const string PackRestored = "pack.restored";
    public const string PackVideoApproved = "pack.video_approved";
    public const string PackApprovalRequested = "pack.approval_requested";
    public const string PackYouTubeUploaded = "pack.youtube_uploaded";
    public const string PackYouTubeFailed = "pack.youtube_failed";
    public const string PackInstagramPublished = "pack.instagram_published";
    public const string PackInstagramFailed = "pack.instagram_failed";
    public const string PackDiscarded = "pack.discarded";
    public const string PackBroughtBack = "pack.brought_back";
    public const string PackScheduled = "pack.scheduled";
    public const string ScheduleCancelled = "pack.schedule_cancelled";
    public const string ScheduleRan = "pack.schedule_ran";
    public const string EchoPaused = "echo.paused";
    public const string EchoResumed = "echo.resumed";
    public const string EchoSettingsSaved = "echo.settings_saved";
    public const string EchoStandupSent = "echo.standup_sent";
    public const string EchoReportSent = "echo.report_sent";
    public const string EchoTopicsEmailed = "echo.topics_emailed";
    public const string EchoAutoPost = "echo.auto_post";
    public const string EchoAutoPostSkipped = "echo.auto_post_skipped";
    public const string PackYouTubeDressed = "pack.youtube_dressed";
    public const string MetricsRead = "metrics.read";
    public const string MetricsLogged = "metrics.logged";
    public const string WeightsReviewed = "weights.reviewed";
    public const string WeightsReset = "weights.reset";
    public const string UploadAdded = "upload.added";
    public const string UploadApproved = "upload.approved";
    public const string UploadPublished = "upload.published";
    public const string UploadFailed = "upload.publish_failed";
    public const string UploadCancelled = "upload.schedule_cancelled";
    public const string UploadDeleted = "upload.deleted";
}
