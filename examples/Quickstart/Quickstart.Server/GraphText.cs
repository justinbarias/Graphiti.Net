namespace Quickstart;

using System.Globalization;
using Graphiti;

/// <summary>The shapes that the tools give to the agent for an entity, a ref, and a date.</summary>
internal static class GraphText
{
    private const int RefLength = 8;

    /// <summary>
    /// The reference id of an episode: the first eight hexadecimal digits of its uuid, in lower case. One section can be
    /// several episodes (section 5 of the Act is five), so the section id is not unique, and the reference comes from the
    /// uuid of the episode. The digits are random or a hash, so two episodes of this graph do not share them. The uuid is
    /// stored in the graph, so the reference is the same in each search and after a restart. Eight characters are short
    /// enough for the model to copy. The page reads the same form (web/app/citations.ts).
    /// </summary>
    /// <param name="episodeUuid">The uuid of the episode.</param>
    /// <returns>The ref.</returns>
    public static string Ref(string episodeUuid) => episodeUuid.Replace("-", string.Empty, StringComparison.Ordinal)[..RefLength].ToLowerInvariant();

    /// <summary>Reads the entities at the two ends of the facts, in one read of the graph.</summary>
    /// <param name="graphiti">The graph.</param>
    /// <param name="edges">The facts.</param>
    /// <param name="cancellationToken">The token that cancels the call.</param>
    /// <returns>The entities by uuid.</returns>
    public static async Task<Dictionary<string, EntityNode>> ReadEntitiesAsync(
        IGraphiti graphiti, IReadOnlyList<EntityEdge> edges, CancellationToken cancellationToken)
    {
        var uuids = edges.SelectMany(e => new[] { e.SourceNodeUuid, e.TargetNodeUuid }).Distinct(StringComparer.Ordinal).ToList();
        return uuids.Count == 0
            ? new Dictionary<string, EntityNode>(StringComparer.Ordinal)
            : (await graphiti.Nodes.Entity.GetByUuidsAsync(uuids, cancellationToken)).ToDictionary(n => n.Uuid, StringComparer.Ordinal);
    }

    /// <summary>The shape of an entity at one end of a fact: its uuid, its name, and its labels other than Entity.</summary>
    /// <param name="entities">The entities by uuid.</param>
    /// <param name="uuid">The uuid of the entity.</param>
    /// <returns>The shape.</returns>
    public static object Entity(Dictionary<string, EntityNode> entities, string uuid) =>
        entities.TryGetValue(uuid, out var node)
            ? new { uuid, name = node.Name, labels = Labels(node) }
            : new { uuid, name = "unknown", labels = new List<string>() };

    /// <summary>The labels of an entity with no default label Entity.</summary>
    /// <param name="node">The entity.</param>
    /// <returns>The labels.</returns>
    public static List<string> Labels(EntityNode node) => node.Labels.Where(l => l != Ontology.DefaultEntityType).ToList();

    /// <summary>A date in the form yyyy-MM-dd, or null.</summary>
    /// <param name="value">The date and time.</param>
    /// <returns>The text.</returns>
    public static string? Date(DateTimeOffset? value) =>
        value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
