using System.ComponentModel;
using Microsoft.Extensions.Configuration;

namespace Admins.Services.ServerControl;

/// <summary>Section <c>AdminsMaps</c> of <c>maps.jsonc</c>, in the format of MapChooser's <c>maps.jsonc</c>.</summary>
public sealed class ServerControlConfiguration
{
    [Description("Maps listed by the admin menu's 'Change map' page, each { \"Name\": \"Dust II\", \"Id\": \"de_dust2\" } or just \"de_dust2\", as in MapChooser's maps.jsonc. The Name is shown for the map, the Id when it is blank. The Id is the map, the Name when it is blank. An Id of digits only, e.g. '3070284539', is a workshop map, as is 'ws:<id|name>'. MinPlayers and MaxPlayers are ignored. Any installed map can also be typed.")]
    public List<MapEntry> Maps { get; set; } =
    [
        new() { Name = "Dust II", Id = "de_dust2" },
        new() { Name = "Mirage", Id = "de_mirage" },
        new() { Name = "Inferno", Id = "de_inferno" },
        new() { Name = "Nuke", Id = "de_nuke" },
        new() { Name = "Ancient", Id = "de_ancient" },
        new() { Name = "Anubis", Id = "de_anubis" },
        new() { Name = "Vertigo", Id = "de_vertigo" },
    ];
}

/// <summary>A map on the 'Change map' page. A plain string in the file is an entry whose Id and Name are both that string.</summary>
public sealed class MapEntry
{
    public string Name { get; set; } = string.Empty;
    public string Id { get; set; } = string.Empty;

    /// <summary>The configuration binder skips a plain string entry for an object-typed list item, so <c>Maps</c> is read through this.</summary>
    internal static MapEntry From(IConfigurationSection item) =>
        item.Value is { } map
            ? new MapEntry { Id = map, Name = map }
            : new MapEntry { Id = item["Id"] ?? string.Empty, Name = item["Name"] ?? string.Empty };
}
