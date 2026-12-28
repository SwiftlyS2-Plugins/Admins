using System.Reflection;
using Admins.Contract;
using Admins.Shared;
using SwiftlyS2.Shared.Commands;
using SwiftlyS2.Shared.Menu;
using SwiftlyS2.Shared.Players;

namespace Admins.Services.Menus;

public sealed partial class AdminMenuService
{
    private const string AdminsPermission = "admins.command.admins";
    private const string GroupsPermission = "admins.command.groups";

    // Every permission Admins checks: its commands', and those checked outside a [Command]. Read when first needed.
    private static string[]? _checkedPermissions;

    private static string[] CheckedPermissions() => _checkedPermissions ??=
    [
        .. typeof(AdminMenuService).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Select(m => m.GetCustomAttribute<Command>()?.Permission)
            .OfType<string>()
            .Concat(["admins.chat", "admins.notify", "admins.esp.alive", "admins.menu.bans", "admins.menu.comms", "admins.commands.vote"]),
    ];

    private bool ManagerAvailable(IPlayer viewer) => _database.Enabled && (Has(viewer, AdminsPermission) || Has(viewer, GroupsPermission));

    private bool Allowed(IPlayer viewer, string permission)
    {
        if (Has(viewer, permission)) return true;

        _messenger.Chat(viewer, "menu.no_permission");
        return false;
    }

    // Groups above the viewer's immunity are neither offered nor managed.
    private IEnumerable<IGroup> ManageableGroups(IPlayer viewer)
    {
        var ceiling = _access.GetImmunity(viewer.SteamID);
        return _access.GetGroupsHere()
            .Where(g => g.Immunity <= ceiling)
            .OrderByDescending(g => g.Immunity)
            .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase);
    }

    private static string Quoted(string value) => value.Contains(' ') ? $"\"{value}\"" : value;

    private IGroup? GroupHere(string name) =>
        _access.GetGroupsHere().FirstOrDefault(g => string.Equals(g.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));

    private static AdminGroupRow GroupRowOf(IGroup group) => new(group.Name, group.Immunity, false);

    private IMenu ManagerPage(IPlayer viewer)
    {
        var (builder, page) = NewPage(AdminMenuIds.Manager, T(viewer, "menu.manager.title"));

        // Static links keyed by their page ids, as on the root.
        if (Has(viewer, AdminsPermission)) builder.Add(Cached(T(viewer, "menu.manager.admins"), () => ManagerAdminsPage(viewer), AdminMenuIds.ManagerAdmins));
        if (Has(viewer, GroupsPermission)) builder.Add(Cached(T(viewer, "menu.manager.groups"), () => ManagerGroupsPage(viewer), AdminMenuIds.ManagerGroups));

        return Build(builder, page);
    }

    #region Admins

    /// <summary>The humans on the server. Players above the viewer's immunity are listed, but locked.</summary>
    private IMenu ManagerAdminsPage(IPlayer viewer)
    {
        var (builder, page) = NewPage(AdminMenuIds.ManagerAdmins, T(viewer, "menu.manager.admins"));
        var rules = new PickRules(HumansOnly: true, NeedSteamId: true, BlockImmune: true);

        builder.AddHeader(Line(_ => T(viewer, "menu.players.empty"), _ => page.Rows.Count == 0));

        return Build(builder, page, () => PlayerRows(viewer, rules, target => ManagerPlayerPage(viewer, target)));
    }

    private IMenu ManagerPlayerPage(IPlayer viewer, PlayerRef target)
    {
        var (builder, page) = NewPage(AdminMenuIds.ManagerPlayer, T(viewer, "menu.manager.player_title", target.Name));
        IMenu? self = null;

        AddPlayerNotices(builder, viewer, target);
        builder.AddHeader(Line(_ => T(viewer, "menu.manager.no_groups"), _ => page.Rows.Count == 0));

        void Refresh() => ShowRows(self!, page, Rows());

        List<IMenuComponent> Rows()
        {
            var admin = _access.GetAdmin(target.SteamId);
            var rows = new List<IMenuComponent>();

            foreach (var group in ManageableGroups(viewer))
            {
                var name = group.Name;
                var on = admin is not null && admin.Groups.Any(g => string.Equals(g?.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));

                rows.Add(new Row(T(viewer, "menu.manager.toggle", name, T(viewer, on ? "menu.on" : "menu.off")), _ =>
                {
                    if (Allowed(viewer, AdminsPermission)) _access.MenuSetAdminGroup(Issuer.From(viewer), target.SteamId, target.Name, name, !on, Refresh);
                })
                {
                    Validating = page.Guard,
                    Tag = new AdminGroupRow(name, group.Immunity, on),
                });
            }

            return rows;
        }

        builder.Add(new Link(T(viewer, "menu.manager.remove_admin"), _ => RemoveAdminConfirm(viewer, target, Refresh))
        {
            VisibleWhen = _ => _access.GetAdmin(target.SteamId) is not null,
            Tag = new AdminActionRow(AdminAction.RemoveAdmin),
        });

        self = Build(builder, page, Rows);
        self.Tag = RowOf(target);
        return self;
    }

    private IMenu RemoveAdminConfirm(IPlayer viewer, PlayerRef target, Action refresh)
    {
        var (builder, page) = NewPage(AdminMenuIds.ManagerPlayerRemove, T(viewer, "menu.manager.remove_admin_title", target.Name));
        AddPlayerNotices(builder, viewer, target);

        builder.Add(new Row(T(viewer, "menu.manager.remove_admin_confirm", target.Name), session =>
        {
            if (Allowed(viewer, AdminsPermission)) _access.MenuRemoveAdmin(Issuer.From(viewer), target.SteamId, target.Name, refresh);
            session.Close();
        })
        {
            Style = DangerStyle,
            Validating = page.Guard,
            Tag = new AdminActionRow(AdminAction.RemoveAdmin),
        });

        var menu = Build(builder, page);
        menu.Tag = RowOf(target);
        return menu;
    }

    #endregion

    #region Groups

    private IMenu ManagerGroupsPage(IPlayer viewer)
    {
        var (builder, page) = NewPage(AdminMenuIds.ManagerGroups, T(viewer, "menu.manager.groups"));
        IMenu? self = null;

        builder.AddHeader(Line(_ => T(viewer, "menu.manager.no_groups"), _ => page.Rows.Count == 0));

        builder.Add(new Row(T(viewer, "menu.manager.create_group"), session => PrintUsage(session, ["!groups give <name> <immunity>"]))
        {
            Validating = page.Guard,
            Tag = new AdminActionRow(AdminAction.CreateGroup),
        });
        page.RowsAt = 1;

        void Refresh() => ShowRows(self!, page, Rows());

        List<IMenuComponent> Rows() =>
        [
            .. ManageableGroups(viewer).Select(group => new Link(group.Name, _ => ManagerGroupPage(viewer, group.Name, self!, Refresh))
            {
                Tag = GroupRowOf(group),
            }),
        ];

        self = Build(builder, page, Rows);
        return self;
    }

    /// <param name="land">The Groups page, where deleting the group goes back to.</param>
    private IMenu ManagerGroupPage(IPlayer viewer, string name, IMenu land, Action refresh)
    {
        var (builder, page) = NewPage(AdminMenuIds.ManagerGroup, name);
        var initial = GroupHere(name);

        // Rechecked on every press: the group may have been deleted or raised above the viewer since the page was built.
        IGroup? Current()
        {
            if (GroupHere(name) is not { } group) return null;
            if (group.Immunity <= _access.GetImmunity(viewer.SteamID)) return group;

            _messenger.Chat(viewer, "command.groups.above_yours", group.Name);
            return null;
        }

        builder.AddHeader(Line(_ => T(viewer, "menu.manager.group_gone"), _ => GroupHere(name) is null, WarnStyle));

        builder.Add(new Row(T(viewer, "menu.manager.immunity"), session =>
        {
            if (!Allowed(viewer, GroupsPermission) || Current() is not { } group) return;

            var permissions = string.Join(',', group.Permissions);
            PrintUsage(session, [$"!groups edit {Quoted(group.Name)} <immunity> {Quoted(permissions)}".TrimEnd()]);
        })
        {
            Validating = page.Guard,
            Tag = new AdminActionRow(AdminAction.Immunity),
        });

        builder.Add(new Link(
            T(viewer, "menu.manager.permissions"),
            _ => Allowed(viewer, GroupsPermission) && Current() is { } group ? PermissionsPage(viewer, group) : null,
            AdminMenuIds.ManagerPermissions));

        builder.Add(new Link(T(viewer, "menu.manager.delete_group"), _ =>
            Allowed(viewer, GroupsPermission) && Current() is { } group ? DeleteGroupConfirm(viewer, group, land, refresh) : null)
        {
            Tag = new AdminActionRow(AdminAction.DeleteGroup),
        });

        var menu = Build(builder, page);
        menu.Tag = initial is null ? new AdminGroupRow(name, 0, false) : GroupRowOf(initial);
        return menu;
    }

    private IMenu DeleteGroupConfirm(IPlayer viewer, IGroup group, IMenu land, Action refresh)
    {
        var (builder, page) = NewPage(AdminMenuIds.ManagerGroupDelete, T(viewer, "menu.manager.delete_group_title", group.Name));

        builder.Add(new Row(T(viewer, "menu.manager.delete_group_confirm", group.Name), _ =>
        {
            if (!Allowed(viewer, GroupsPermission)) return;

            _access.MenuRemoveGroup(Issuer.From(viewer), group.Name, refresh);
            land.Open(viewer);
        })
        {
            Style = DangerStyle,
            Validating = page.Guard,
            Tag = new AdminActionRow(AdminAction.DeleteGroup),
        });

        var menu = Build(builder, page);
        menu.Tag = GroupRowOf(group);
        return menu;
    }

    /// <summary>
    /// The permissions Admins checks and every one already on a group or an admin, each a toggle. Picks are kept until
    /// <see cref="AdminAction.Save"/>; leaving the page drops them, since it is built anew each time it opens.
    /// </summary>
    private IMenu PermissionsPage(IPlayer viewer, IGroup group)
    {
        var (builder, page) = NewPage(AdminMenuIds.ManagerPermissions, T(viewer, "menu.manager.permissions_title", group.Name));
        var name = group.Name;

        static IEnumerable<string> Clean(IEnumerable<string?> permissions) =>
            permissions.Select(p => p?.Trim()).Where(p => !string.IsNullOrEmpty(p)).OfType<string>();

        var picks = new HashSet<string>(Clean(group.Permissions), StringComparer.Ordinal);
        var all = Clean(CheckedPermissions()
                .Concat(_access.GetAllGroups().SelectMany(g => g.Permissions))
                .Concat(_access.GetAllAdmins().SelectMany(a => a.Permissions)))
            .Concat(picks)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

        List<string> Picked() => [.. picks.Order(StringComparer.Ordinal)];

        builder.Add(new Row(T(viewer, "menu.manager.save"), session =>
        {
            if (!Allowed(viewer, GroupsPermission)) return;

            _access.MenuSaveGroup(Issuer.From(viewer), name, Picked());
            session.Close();
        })
        {
            Validating = page.Guard,
            Tag = new AdminActionRow(AdminAction.Save),
        });

        builder.Add(new Row(T(viewer, "menu.manager.add_permission"), session =>
        {
            var immunity = _access.GetGroup(name)?.Immunity ?? group.Immunity;
            PrintUsage(session, [$"!groups edit {Quoted(name)} {immunity} {Quoted(string.Join(',', Picked().Append("<permission>")))}"]);
        })
        {
            Tag = new AdminActionRow(AdminAction.AddPermission),
        });

        foreach (var permission in all)
        {
            Row row = null!;
            row = new Row(string.Empty, session =>
            {
                if (!picks.Remove(permission)) picks.Add(permission);
                row.Tag = new AdminPermissionRow(permission, picks.Contains(permission));
                session.Invalidate();
            })
            {
                TextProvider = _ => T(viewer, "menu.manager.toggle", permission, T(viewer, picks.Contains(permission) ? "menu.on" : "menu.off")),
                Tag = new AdminPermissionRow(permission, picks.Contains(permission)),
            };
            builder.Add(row);
        }

        var menu = Build(builder, page);
        menu.Tag = GroupRowOf(group);
        return menu;
    }

    #endregion
}
