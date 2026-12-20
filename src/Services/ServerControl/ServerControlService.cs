using System.Globalization;
using Admins.Shared;
using Microsoft.Extensions.Options;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Commands;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace Admins.Services.ServerControl;

public sealed class ServerControlService
{
    private const float MapChangeDelaySeconds = 3f;

    // Long enough to cover the delay and the changelevel; a change that never happens (bad workshop id) stops blocking after it.
    private const long MapChangePendingMs = 15_000;

    private readonly ISwiftlyCore _core;
    private readonly IOptionsMonitor<ServerControlConfiguration> _config;
    private readonly Messenger _messenger;
    private long _mapChangeUntil;

    public ServerControlService(ISwiftlyCore core, IOptionsMonitor<ServerControlConfiguration> config, Messenger messenger)
    {
        _core = core;
        _config = config;
        _messenger = messenger;

        core.Registrator.Register(this);
    }

    [Command("restartround", permission: "admins.commands.restartround")]
    [CommandAlias("rr")]
    public void RestartRoundCommand(ICommandContext context)
    {
        var issuer = Issuer.From(context);
        var delay = 1f;

        if (context.Args.Length > 0
            && (!float.TryParse(context.Args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out delay) || delay < 0 || delay > 300))
        {
            _messenger.Reply(issuer, "command.invalid_value_range", context.Args[0], "delay", 0, 300);
            return;
        }

        RestartRound(issuer, delay);
    }

    [Command("say", permission: "admins.commands.say")]
    public void SayCommand(ICommandContext context)
    {
        var issuer = Issuer.From(context);
        if (context.Args.Length == 0)
        {
            _messenger.Syntax(issuer, "say", "<message>");
            return;
        }

        _messenger.Broadcast("command.say", issuer.Name, string.Join(' ', context.Args));
    }

    [Command("csay", permission: "admins.commands.csay")]
    public void CenterSayCommand(ICommandContext context)
    {
        var issuer = Issuer.From(context);
        if (context.Args.Length == 0)
        {
            _messenger.Syntax(issuer, "csay", "<message>");
            return;
        }

        _core.PlayerManager.SendCenter($"{issuer.Name}: {string.Join(' ', context.Args)}");
    }

    [Command("rcon", permission: "admins.commands.rcon")]
    public void RconCommand(ICommandContext context)
    {
        var issuer = Issuer.From(context);
        if (context.Args.Length == 0)
        {
            _messenger.Syntax(issuer, "rcon", "<command>");
            return;
        }

        _core.Engine.ExecuteCommand(string.Join(' ', context.Args));
    }

    [Command("map", permission: "admins.commands.map")]
    [CommandAlias("changemap")]
    public void MapCommand(ICommandContext context)
    {
        var issuer = Issuer.From(context);
        if (context.Args.Length == 0)
        {
            _messenger.Syntax(issuer, "map", "<map_name|ws:workshop_id>");
            return;
        }

        ChangeMap(issuer, context.Args[0]);
    }

    [Command("clean", permission: "admins.commands.clean")]
    public void CleanCommand(ICommandContext context) => CleanWeapons(Issuer.From(context));

    public void RestartRound(Issuer issuer, float delay)
    {
        if (_core.EntitySystem.GetGameRules() is { IsValid: true } rules)
        {
            rules.TerminateRound(RoundEndReason.RoundDraw, delay);
        }

        _messenger.Broadcast("command.restartround", issuer.Name, delay);
    }

    public bool MapChangePending => Environment.TickCount64 < _mapChangeUntil;

    /// <summary><c>maps.jsonc</c>'s maps, each entry read by MapChooser's rule.</summary>
    public IReadOnlyList<MapEntry> Maps =>
    [
        .. _config.CurrentValue.Maps
            .Select(m => (Id: m?.Id?.Trim() ?? string.Empty, Name: m?.Name?.Trim() ?? string.Empty))
            .Select(m => m.Id.Length > 0 ? m : m with { Id = m.Name })
            .Where(m => m.Id.Length > 0)
            .DistinctBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .Select(m => new MapEntry { Id = m.Id, Name = m.Name.Length > 0 ? m.Name : m.Id }),
    ];

    /// <summary>The configured Name of <paramref name="map"/> when it matches an Id (ignoring case), otherwise the map as typed.</summary>
    public string MapName(string map)
    {
        var id = map.Trim();
        return Maps.FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Name ?? id;
    }

    /// <summary>
    /// Whether <paramref name="map"/> names an installed map or a workshop map (an id of digits only, or <c>ws:&lt;id|name&gt;</c>).
    /// </summary>
    public bool IsKnownMap(string map)
    {
        var name = map.Trim();
        return name.StartsWith("ws:", StringComparison.OrdinalIgnoreCase)
            ? IsWorkshopName(name[3..])
            : IsWorkshopId(name) || (name.Length > 0 && _core.Engine.IsMapValid(name));
    }

    // Pasted into a server command, where ';' or a line break would start another one and '"' would unbalance its quoting.
    private static bool IsWorkshopName(string name) =>
        name.Length > 0 && !name.Any(c => c is ';' or '"' || char.IsWhiteSpace(c) || char.IsControl(c));

    private static bool IsWorkshopId(string name) => name.Length > 0 && name.All(char.IsAsciiDigit);

    /// <summary>
    /// Changes the map after a short delay. An id of digits only, <c>ws:&lt;id&gt;</c> or <c>ws:&lt;name&gt;</c> selects a workshop map.
    /// </summary>
    public bool ChangeMap(Issuer issuer, string map)
    {
        var name = map.Trim();
        string command;

        if (MapChangePending)
        {
            _messenger.Reply(issuer, "command.map_pending");
            return false;
        }

        if (name.StartsWith("ws:", StringComparison.OrdinalIgnoreCase))
        {
            var workshop = name[3..];
            if (!IsWorkshopName(workshop))
            {
                _messenger.Reply(issuer, "command.map_not_found", name);
                return false;
            }

            command = ulong.TryParse(workshop, out var id) ? $"host_workshop_map {id}" : $"ds_workshop_changelevel {workshop}";
        }
        else if (IsWorkshopId(name))
        {
            command = $"host_workshop_map {name}";
        }
        else
        {
            if (!_core.Engine.IsMapValid(name))
            {
                _messenger.Reply(issuer, "command.map_not_found", name);
                return false;
            }

            command = $"changelevel {name}";
        }

        _messenger.Broadcast("command.changing_map", issuer.Name, MapName(name));
        _mapChangeUntil = Environment.TickCount64 + MapChangePendingMs;
        _core.Scheduler.DelayBySeconds(MapChangeDelaySeconds, () => _core.Engine.ExecuteCommand(command));
        return true;
    }

    public void CleanWeapons(Issuer issuer)
    {
        var count = 0;

        foreach (var entity in _core.EntitySystem.GetAllEntitiesByClass<CBaseEntity>().ToList())
        {
            if (!entity.IsValid) continue;

            var name = entity.DesignerName;
            if (name.StartsWith("weapon_", StringComparison.Ordinal) && name != "weapon_c4" && !entity.OwnerEntity.IsValid)
            {
                entity.Despawn();
                count++;
            }
        }

        _messenger.Broadcast("command.clean_success", issuer.Name, count);
    }
}
