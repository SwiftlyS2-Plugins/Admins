using System.ComponentModel;

namespace Admins.Services.Notifications;

public sealed class NotificationsConfiguration
{
    [Description("Chat line to admins with admins.notify when a player with bans or sanctions on record joins. false stops it for everyone, without changing permissions. Needs the database.")]
    public bool RecordAlerts { get; set; } = true;
}
