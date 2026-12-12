#nullable enable
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace CaorenCup.Gamemodes.Infection;

public enum InfectionTerritorySide { T, CT, Neutral }

public sealed record InfectionMapRevision(string Map, string Build, string NavigationSha256);
public readonly record struct InfectionTerritoryPosition(double X, double Y, double Z);

// NavFloorCenter is an offline probe location, not a live-approved teleport origin.
public sealed record InfectionSpawnCandidate(string TerritoryId, int AreaId, InfectionTerritoryPosition NavFloorCenter);
public sealed record InfectionNativeTSpawn(int SourceId, string TerritoryId, int AreaId, InfectionTerritoryPosition Origin);

public sealed record InfectionTerritoryPortal(
    string FirstTerritoryId, string SecondTerritoryId, int FirstAreaId, int SecondAreaId,
    InfectionTerritoryPosition FirstPosition, InfectionTerritoryPosition SecondPosition, double HeightDelta);

public sealed class InfectionTerritoryDefinition
{
    internal InfectionTerritoryDefinition(string id, InfectionTerritorySide? permanentSide, int? anchorAreaId,
        int[] areaIds, string[] neighbors, InfectionSpawnCandidate[] spawnCandidates)
    {
        Id = id;
        PermanentSide = permanentSide;
        AnchorAreaId = anchorAreaId;
        AreaIds = Array.AsReadOnly(areaIds);
        Neighbors = Array.AsReadOnly(neighbors);
        SpawnCandidates = Array.AsReadOnly(spawnCandidates);
    }

    public string Id { get; }
    public InfectionTerritorySide? PermanentSide { get; }
    public InfectionTerritorySide InitialSide => PermanentSide ?? InfectionTerritorySide.Neutral;
    public int? AnchorAreaId { get; }
    public IReadOnlyList<int> AreaIds { get; }
    public IReadOnlyList<string> Neighbors { get; }
    public IReadOnlyList<InfectionSpawnCandidate> SpawnCandidates { get; }
}

/// <summary>A structurally checked offline candidate. Loading it does not validate live geometry or spawning.</summary>
public sealed class InfectionTerritoryMap
{
    public const string OfflineCandidateStatus = "offline-topology-candidate";

    private InfectionTerritoryMap(InfectionMapRevision revision, InfectionTerritoryDefinition[] territories,
        Dictionary<int, string> areaLookup, InfectionTerritoryPortal[] portals, InfectionNativeTSpawn[] nativeTSpawns)
    {
        Revision = revision;
        Territories = System.Array.AsReadOnly(territories);
        ById = territories.ToFrozenDictionary(t => t.Id, StringComparer.Ordinal);
        TerritoryIdByArea = areaLookup.ToFrozenDictionary();
        Portals = System.Array.AsReadOnly(portals);
        OfflineNativeTSpawns = System.Array.AsReadOnly(nativeTSpawns);
    }

    public InfectionMapRevision Revision { get; }
    public string Status => OfflineCandidateStatus;
    public IReadOnlyList<InfectionTerritoryDefinition> Territories { get; }
    public IReadOnlyDictionary<string, InfectionTerritoryDefinition> ById { get; }
    public IReadOnlyDictionary<int, string> TerritoryIdByArea { get; }
    public IReadOnlyList<InfectionTerritoryPortal> Portals { get; }
    public IReadOnlyList<InfectionNativeTSpawn> OfflineNativeTSpawns { get; }

    /// <summary>Leaves the input stream open. Pass an independently known revision to reject a mismatch.</summary>
    /// <exception cref="InvalidDataException">Malformed JSON, inconsistent structure or a revision mismatch.</exception>
    public static InfectionTerritoryMap LoadOfflineCandidate(Stream json, InfectionMapRevision? expectedRevision = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Invalid territory JSON.", ex);
        }

        using (document)
            return Parse(document.RootElement, expectedRevision);
    }

    private static InfectionTerritoryMap Parse(JsonElement root, InfectionMapRevision? expectedRevision)
    {
        var revision = new InfectionMapRevision(Text(Field(root, "map"), "map"),
            Text(Field(root, "verifiedBuild"), "verifiedBuild"), Text(Field(root, "navigationSha256"), "navigationSha256"));
        Require(revision.NavigationSha256.Length == 64 && revision.NavigationSha256.All(Uri.IsHexDigit), "Bad navigationSha256.");
        Require(Text(Field(root, "status"), "status") == OfflineCandidateStatus, "Expected offline candidate status.");
        if (expectedRevision is not null)
            Require(revision.Map == expectedRevision.Map && revision.Build == expectedRevision.Build &&
                string.Equals(revision.NavigationSha256, expectedRevision.NavigationSha256, StringComparison.OrdinalIgnoreCase),
                "Territory candidate revision mismatch.");

        var areaLookup = new Dictionary<int, string>();
        var territories = new Dictionary<string, InfectionTerritoryDefinition>(StringComparer.Ordinal);
        var nativeSpawns = new List<InfectionNativeTSpawn>();
        var nativeIds = new HashSet<int>();
        var floorPositions = new HashSet<InfectionTerritoryPosition>();
        foreach (var zone in Array(Field(root, "territories"), "territories"))
        {
            var id = Text(Field(zone, "id"), "territory.id");
            Require(!territories.ContainsKey(id), $"Duplicate territory '{id}'.");
            var permanentField = Field(zone, "permanentSide");
            InfectionTerritorySide? permanent = permanentField.ValueKind == JsonValueKind.Null ? null : Side(permanentField, id);
            var initial = Field(zone, "initialSide");
            // Existing server profiles used CT for every claimable region; ownership now starts neutral.
            bool validInitial = permanent is { } fixedSide ? Side(initial, id) == fixedSide :
                initial.ValueKind == JsonValueKind.String && initial.GetString() is "CT" or "neutral";
            Require(validInitial, $"Bad initial side for '{id}'.");

            var areas = Array(Field(zone, "areaIds"), $"{id}.areaIds").Select(x => PositiveInt(x, $"{id}.areaIds")).ToArray();
            Require(areas.Length > 0, $"Territory '{id}' must contain areas.");
            foreach (var area in areas)
                Require(areaLookup.TryAdd(area, id), $"Area {area} appears more than once.");
            var anchorField = Field(zone, "anchorArea");
            int? anchor = anchorField.ValueKind == JsonValueKind.Null && permanent.HasValue
                ? null : PositiveInt(anchorField, $"{id}.anchorArea");
            Require(anchor is not { } anchorId || areaLookup.GetValueOrDefault(anchorId) == id,
                $"Anchor of '{id}' is not in its areas.");

            var candidates = new List<InfectionSpawnCandidate>();
            foreach (var spawn in Array(Field(zone, "clearanceCandidateSpawns"), $"{id}.clearanceCandidateSpawns"))
            {
                Require(permanent != InfectionTerritorySide.CT, $"T spawn in permanent CT territory '{id}'.");
                var area = PositiveInt(Field(spawn, "area"), $"{id}.spawn.area");
                Require(areaLookup.GetValueOrDefault(area) == id, $"Spawn area {area} is not in '{id}'.");
                if (spawn.TryGetProperty("navFloorCenter", out var floor))
                {
                    Require(!spawn.TryGetProperty("origin", out _) && !spawn.TryGetProperty("sourceId", out _), $"Mixed spawn forms in '{id}'.");
                    var position = Position(floor, $"{id}.spawn.navFloorCenter");
                    Require(floorPositions.Add(position), $"Duplicate candidate position in '{id}'.");
                    candidates.Add(new InfectionSpawnCandidate(id, area, position));
                }
                else
                {
                    Require(permanent == InfectionTerritorySide.T, $"Native T spawn outside T home in '{id}'.");
                    var source = PositiveInt(Field(spawn, "sourceId"), $"{id}.spawn.sourceId");
                    Require(nativeIds.Add(source), $"Duplicate native T spawn sourceId {source}.");
                    nativeSpawns.Add(new InfectionNativeTSpawn(source, id, area, Position(Field(spawn, "origin"), $"{id}.spawn.origin")));
                }
            }

            var neighbors = Array(Field(zone, "neighbors"), $"{id}.neighbors").Select(x => Text(x, $"{id}.neighbors")).ToArray();
            Require(neighbors.Distinct(StringComparer.Ordinal).Count() == neighbors.Length, $"Duplicate neighbor of '{id}'.");
            territories.Add(id, new InfectionTerritoryDefinition(id, permanent, anchor, areas, neighbors, candidates.ToArray()));
        }
        Require(territories.Values.Any(x => x.PermanentSide == InfectionTerritorySide.T) &&
            territories.Values.Any(x => x.PermanentSide == InfectionTerritorySide.CT), "Both permanent sides need a home.");

        var edges = new HashSet<(string, string)>();
        foreach (var zone in territories.Values)
        foreach (var neighbor in zone.Neighbors)
        {
            Require(neighbor != zone.Id && territories.TryGetValue(neighbor, out var other) &&
                other.Neighbors.Contains(zone.Id, StringComparer.Ordinal), $"Bad or one-way link '{zone.Id}' -> '{neighbor}'.");
            edges.Add(Edge(zone.Id, neighbor));
        }

        var evidencedEdges = new HashSet<(string, string)>();
        var portalAreaPairs = new HashSet<(int, int)>();
        var portals = new List<InfectionTerritoryPortal>();
        foreach (var portal in Array(Field(root, "adjacentPortals"), "adjacentPortals"))
        {
            var zones = FixedArray(Field(portal, "zones"), "portal.zones", 2);
            var areas = FixedArray(Field(portal, "areaIds"), "portal.areaIds", 2);
            var positions = FixedArray(Field(portal, "positions"), "portal.positions", 2);
            var first = Text(zones[0], "portal.zones");
            var second = Text(zones[1], "portal.zones");
            var edge = Edge(first, second);
            Require(edges.Contains(edge), $"Portal '{first}' / '{second}' is not a declared link.");
            var firstArea = PositiveInt(areas[0], "portal.areaIds");
            var secondArea = PositiveInt(areas[1], "portal.areaIds");
            Require(areaLookup.GetValueOrDefault(firstArea) == first && areaLookup.GetValueOrDefault(secondArea) == second,
                $"Portal endpoints are not in '{first}' / '{second}'.");
            Require(portalAreaPairs.Add((Math.Min(firstArea, secondArea), Math.Max(firstArea, secondArea))), "Duplicate portal area pair.");
            var firstPosition = Position(positions[0], "portal.positions[0]");
            var secondPosition = Position(positions[1], "portal.positions[1]");
            var delta = Finite(Field(portal, "heightDelta"), "portal.heightDelta");
            // Candidate JSON rounds the endpoint coordinates and reported height delta independently.
            Require(delta >= 0 && Math.Abs(delta - Math.Abs(firstPosition.Z - secondPosition.Z)) <= 0.02, "Inconsistent portal heightDelta.");
            evidencedEdges.Add(edge);
            portals.Add(new InfectionTerritoryPortal(first, second, firstArea, secondArea, firstPosition, secondPosition, delta));
        }
        Require(edges.SetEquals(evidencedEdges), "Every territory link needs a configured portal.");

        if (root.TryGetProperty("partition", out var partition))
        {
            var main = PositiveInt(Field(partition, "mainConnectedAreas"), "partition.mainConnectedAreas");
            var all = PositiveInt(Field(partition, "playerAreas"), "partition.playerAreas");
            var assigned = PositiveInt(Field(partition, "assignedAreas"), "partition.assignedAreas");
            var islands = Integer(Field(partition, "separateNavigationIslands"), "partition.separateNavigationIslands");
            Require(assigned == areaLookup.Count && assigned == main && all >= main && all - main == islands &&
                !Array(Field(partition, "unassignedMainAreaIds"), "partition.unassignedMainAreaIds").Any(), "Inconsistent navigation partition.");
        }

        return new InfectionTerritoryMap(revision, territories.Values.OrderBy(x => x.Id, StringComparer.Ordinal).ToArray(),
            areaLookup, portals.ToArray(), nativeSpawns.ToArray());
    }

    private static (string, string) Edge(string a, string b) => string.CompareOrdinal(a, b) < 0 ? (a, b) : (b, a);

    private static InfectionTerritorySide Side(JsonElement value, string id) => value.ValueKind == JsonValueKind.String
        ? value.GetString() switch
        {
            "T" => InfectionTerritorySide.T,
            "CT" => InfectionTerritorySide.CT,
            _ => throw new InvalidDataException($"Unrecognized side for '{id}'.")
        }
        : throw new InvalidDataException($"Expected side for '{id}'.");

    private static JsonElement Field(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var result)
            ? result : throw new InvalidDataException($"Expected field '{name}'.");

    private static string Text(JsonElement value, string label) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } s && s == s.Trim()
            ? s : throw new InvalidDataException($"Expected non-empty text for '{label}'.");

    private static int Integer(JsonElement value, string label) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n)
            ? n : throw new InvalidDataException($"Expected integer for '{label}'.");

    private static int PositiveInt(JsonElement value, string label)
    {
        var n = Integer(value, label);
        Require(n > 0, $"Expected positive integer for '{label}'.");
        return n;
    }

    private static double Finite(JsonElement value, string label) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var n) && double.IsFinite(n)
            ? n : throw new InvalidDataException($"Expected finite number for '{label}'.");

    private static JsonElement.ArrayEnumerator Array(JsonElement value, string label) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : throw new InvalidDataException($"Expected array for '{label}'.");

    private static JsonElement[] FixedArray(JsonElement value, string label, int count)
    {
        Require(value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == count, $"Expected {count} entries for '{label}'.");
        return value.EnumerateArray().ToArray();
    }

    private static InfectionTerritoryPosition Position(JsonElement value, string label)
    {
        var v = FixedArray(value, label, 3);
        return new InfectionTerritoryPosition(Finite(v[0], label), Finite(v[1], label), Finite(v[2], label));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidDataException(message);
    }
}
