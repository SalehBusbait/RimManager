using System.Collections.Immutable;
using System.Xml.Linq;
using RimManager.Core.Domain;

namespace RimManager.Core.Parsing;

/// <summary>Parses <c>ModsConfig.xml</c> (root <c>ModsConfigData</c>) into a <see cref="ModsConfig"/>.</summary>
public static class ModsConfigParser
{
    /// <summary>
    /// Parses, or reports failure without throwing. For the load path, where a mangled
    /// <c>ModsConfig.xml</c> must cost the game's ORDER and nothing else.
    /// <para>
    /// Null on failure, deliberately — never an empty <see cref="ModsConfig"/>. An empty
    /// one is a confident claim that the game has no active mods, which the drift check
    /// would read as the user having removed all of them; null says "unknown", which is
    /// the truth and a state the app already handles, because the file is also allowed
    /// not to exist.
    /// </para>
    /// </summary>
    public static bool TryParse(string xml, out ModsConfig? config)
    {
        try
        {
            config = Parse(xml);
            return true;
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or FormatException)
        {
            config = null;
            return false;
        }
    }

    public static ModsConfig Parse(string xml)
    {
        var doc = XDocument.Parse(xml);
        var root = doc.Root
            ?? throw new FormatException("ModsConfig.xml has no root element.");

        var version = root.Element("version")?.Value.Trim() ?? string.Empty;
        var active = LiIds(root.Element("activeMods"));
        var known = LiIds(root.Element("knownExpansions"));

        return new ModsConfig(version, active, known);
    }

    private static ImmutableArray<ModId> LiIds(XElement? container)
    {
        if (container is null) return [];

        var ids = ImmutableArray.CreateBuilder<ModId>();
        foreach (var li in container.Elements("li"))
        {
            if (ModId.TryFrom(li.Value.Trim(), out var id))
            {
                ids.Add(id);
            }
        }

        return ids.ToImmutable();
    }
}
