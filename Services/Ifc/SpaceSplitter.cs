using System.IO;
using System.Text;

namespace BimyRevit.Services.Ifc;

/// <summary>
/// Takes the spaces out of the model Revit converts, and gives them a file of
/// their own.
///
/// Revit's importer makes a room of every IfcSpace while the rest of the model
/// is still arriving, and from then on recomputes the rooms' geometry as walls,
/// roofs and vaults are added around them. In most models that costs seconds.
/// In St Peter's Basilica (84 spaces under faceted domes) Revit was still inside
/// one room's geometry after 30 minutes, and never finished; without its spaces
/// the same file converts in three. What stalls is the room volume, against
/// shapes given as faces (faceted breps, face sets) — so only a file with such
/// shapes is split; any other opens as it is, its rooms Revit's own.
///
/// For such a file, Revit opens the model from a copy with no spaces, and the spaces from a
/// second copy with nothing but the spatial tree and the spaces themselves (and
/// their property sets) — no walls to bound them, so those rooms are made at
/// once. <see cref="RoomTransfer"/> then copies the rooms into the finished
/// model, where each is computed once.
///
/// In the model copy, everything that only links to a space goes with it (space
/// boundaries, its property and type links), and an element contained in a
/// space is contained in the space's storey instead. In the spaces copy, every
/// placed element goes, and every relationship that named one is cut back to
/// what is left. Like <see cref="IfcStyler"/> this reads text, not geometry:
/// statements are copied byte for byte, and only a relationship that names a
/// removed entity is rewritten.
/// </summary>
internal static class SpaceSplitter
{
    /// <param name="Faceted">Shapes given as faces (a dome's shell, a vault): what Revit's room volumes can stall on.</param>
    /// <param name="Unbounded">
    /// GlobalIds of the spaces the file gives no boundaries (IfcRelSpaceBoundary). Revit's importer
    /// draws such a space's outline as room-separation lines; a bounded space it leaves to its walls.
    /// </param>
    internal sealed record Outcome(int Spaces, string? ModelPath, string? SpacesPath, int Faceted = 0, IReadOnlySet<string>? Unbounded = null);

    internal sealed record Parts(byte[] Model, byte[] SpacesOnly, int Spaces, int Faceted = 0, IReadOnlySet<string>? Unbounded = null);

    private static readonly HashSet<string> FacetedShapes = new(StringComparer.Ordinal)
    {
        "IFCFACETEDBREP", "IFCFACETEDBREPWITHVOIDS", "IFCPOLYGONALFACESET", "IFCTRIANGULATEDFACESET",
        "IFCTRIANGULATEDIRREGULARNETWORK", "IFCADVANCEDBREP", "IFCADVANCEDBREPWITHVOIDS", "IFCSHELLBASEDSURFACEMODEL",
    };

    // The spatial tree: what the spaces copy keeps besides the spaces.
    private static readonly HashSet<string> Spatial = new(StringComparer.Ordinal)
    {
        "IFCPROJECT", "IFCSITE", "IFCBUILDING", "IFCBUILDINGSTOREY", "IFCSPACE",
        "IFCFACILITY", "IFCFACILITYPART", "IFCBRIDGE", "IFCBRIDGEPART", "IFCROAD", "IFCROADPART",
        "IFCRAILWAY", "IFCRAILWAYPART", "IFCMARINEFACILITY", "IFCMARINEPART", "IFCEXTERNALSPATIALELEMENT",
    };

    /// <summary>
    /// Writes <c>&lt;name&gt;.model.ifc</c> and <c>&lt;name&gt;.spaces.ifc</c> beside
    /// <paramref name="ifcPath"/> when it has spaces and faceted shapes; otherwise
    /// writes nothing, and the file is opened as it is.
    /// </summary>
    public static Outcome Prepare(string ifcPath)
    {
        var parts = Split(File.ReadAllBytes(ifcPath));
        if (parts is null) return new Outcome(0, null, null);
        // Without faceted shapes Revit's own import finishes its rooms, and they
        // are its rooms exactly — bounded by the walls they were made among.
        if (parts.Faceted == 0) return new Outcome(parts.Spaces, null, null);

        var dir = Path.GetDirectoryName(Path.GetFullPath(ifcPath))!;
        var stem = Path.GetFileNameWithoutExtension(ifcPath);
        var model = Path.Combine(dir, stem + ".model.ifc");
        var spaces = Path.Combine(dir, stem + ".spaces.ifc");
        File.WriteAllBytes(model, parts.Model);
        File.WriteAllBytes(spaces, parts.SpacesOnly);
        return new Outcome(parts.Spaces, model, spaces, parts.Faceted, parts.Unbounded);
    }

    /// <summary>The two copies, or null when the file has no spaces or is cut off.</summary>
    internal static Parts? Split(byte[] bytes)
    {
        var spans = Scan(bytes, out var complete);
        if (!complete) return null;

        var spaces = new HashSet<long>();
        var placed = new HashSet<long>();          // elements: what the spaces copy leaves out
        var parentOf = new Dictionary<long, long>(); // space → what aggregates it
        var faceted = 0;
        var guidOf = new Dictionary<long, string>();
        var boundedRefs = new HashSet<long>(); // everything a space boundary names
        foreach (var s in spans)
        {
            if (s.Keyword == "IFCSPACE")
            {
                spaces.Add(s.Id);
                if (s.ArgsEnd - s.ArgsStart > 23 && bytes[s.ArgsStart] == (byte)'\'' && bytes[s.ArgsStart + 23] == (byte)'\'')
                    guidOf[s.Id] = Encoding.Latin1.GetString(bytes, s.ArgsStart + 1, 22);
                continue;
            }
            if (s.Keyword.StartsWith("IFCRELSPACEBOUNDARY", StringComparison.Ordinal))
            {
                boundedRefs.UnionWith(IfcInspector.References(Args(bytes, s)));
                continue;
            }
            if (FacetedShapes.Contains(s.Keyword)) { faceted++; continue; }
            if (s.Keyword == "IFCRELAGGREGATES")
            {
                var args = IfcInspector.SplitArgs(Args(bytes, s));
                if (args.Count > 5 && IfcInspector.Reference(args[4]) is { } whole)
                    foreach (var part in IfcInspector.References(args[5])) parentOf.TryAdd(part, whole);
                continue;
            }
            if (IsPlacedElement(bytes, s)) placed.Add(s.Id);
        }
        if (spaces.Count == 0) return null;

        // A space inside a space moves to the first ancestor that is not one.
        var rehome = new Dictionary<long, long>();
        foreach (var space in spaces)
        {
            var at = space;
            for (var hops = 0; hops < 16 && spaces.Contains(at) && parentOf.TryGetValue(at, out var up); hops++) at = up;
            if (!spaces.Contains(at)) rehome[space] = at;
        }

        var model = Write(bytes, spans, s =>
        {
            if (spaces.Contains(s.Id) || s.Keyword.StartsWith("IFCRELSPACEBOUNDARY", StringComparison.Ordinal)) return Drop;
            return s.Keyword.StartsWith("IFCREL", StringComparison.Ordinal) ? Rewrite(bytes, s, spaces, rehome) : null;
        });
        var spacesOnly = Write(bytes, spans, s =>
        {
            if (placed.Contains(s.Id)) return Drop;
            return s.Keyword.StartsWith("IFCREL", StringComparison.Ordinal) ? Rewrite(bytes, s, placed, null) : null;
        });
        var unbounded = spaces.Where(id => !boundedRefs.Contains(id) && guidOf.ContainsKey(id))
            .Select(id => guidOf[id]).ToHashSet(StringComparer.Ordinal);
        return new Parts(model, spacesOnly, spaces.Count, faceted, unbounded);
    }

    /// <summary>
    /// An element with a place in the model: a GlobalId first, and an object
    /// placement sixth — which types, property sets, groups and the project lack.
    /// </summary>
    private static bool IsPlacedElement(byte[] bytes, Span s)
    {
        if (Spatial.Contains(s.Keyword) || s.Keyword.StartsWith("IFCREL", StringComparison.Ordinal)) return false;
        if (s.ArgsEnd - s.ArgsStart < 24 || bytes[s.ArgsStart] != (byte)'\'' || bytes[s.ArgsStart + 23] != (byte)'\'') return false;
        var args = IfcInspector.SplitArgs(Args(bytes, s));
        return args.Count > 6 && IfcInspector.Reference(args[5]) is not null;
    }

    private const string Drop = "\0drop";

    /// <summary>
    /// A relationship without the removed entities: lists lose them, a single
    /// reference to one is moved to <paramref name="rehome"/>'s target when it is
    /// a containment's structure, and otherwise the relationship goes (Drop), as
    /// it does when a list it named them in is left empty. Null: unchanged.
    /// </summary>
    private static string? Rewrite(byte[] bytes, Span s, HashSet<long> removed, Dictionary<long, long>? rehome)
    {
        var text = Args(bytes, s);
        if (!IfcInspector.References(text).Any(removed.Contains)) return null;

        var args = IfcInspector.SplitArgs(text);
        for (var i = 1; i < args.Count; i++)
        {
            var arg = args[i].Trim();
            if (arg.StartsWith('('))
            {
                var items = IfcInspector.SplitArgs(arg[1..^1]).Select(x => x.Trim()).ToList();
                var kept = items.Where(x => !(IfcInspector.Reference(x) is { } id && removed.Contains(id))).ToList();
                if (kept.Count == items.Count) continue;
                if (kept.Count == 0) return Drop;
                args[i] = "(" + string.Join(",", kept) + ")";
            }
            else if (IfcInspector.Reference(arg) is { } id && removed.Contains(id))
            {
                if (rehome is not null && s.Keyword == "IFCRELCONTAINEDINSPATIALSTRUCTURE" && rehome.TryGetValue(id, out var to))
                    args[i] = "#" + to;
                else
                    return Drop;
            }
        }
        return $"#{s.Id}={s.Keyword}({string.Join(",", args)});";
    }

    private static byte[] Write(byte[] bytes, List<Span> spans, Func<Span, string?> change)
    {
        using var output = new MemoryStream(bytes.Length);
        var at = 0;
        foreach (var s in spans)
        {
            var to = change(s);
            if (to is null) continue; // copied with the bytes around it
            output.Write(bytes, at, s.Start - at);
            if (!ReferenceEquals(to, Drop))
            {
                var text = Encoding.Latin1.GetBytes(to);
                output.Write(text, 0, text.Length);
            }
            at = s.End;
        }
        output.Write(bytes, at, bytes.Length - at);
        return output.ToArray();
    }

    private static string Args(byte[] bytes, Span s) => Encoding.Latin1.GetString(bytes, s.ArgsStart, s.ArgsEnd - s.ArgsStart);

    /// <summary>One <c>#id=KEYWORD(args);</c> of the data section, as byte offsets; End is past the ';'.</summary>
    internal readonly record struct Span(long Id, string Keyword, int Start, int End, int ArgsStart, int ArgsEnd);

    /// <summary>The data section's entity statements; complete when its ENDSEC was reached.</summary>
    internal static List<Span> Scan(byte[] b, out bool complete)
    {
        var spans = new List<Span>();
        complete = false;
        var inData = false;
        var i = 0;
        while (i < b.Length)
        {
            // Between statements: whitespace and comments.
            if (b[i] is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t') { i++; continue; }
            if (b[i] == (byte)'/' && i + 1 < b.Length && b[i + 1] == (byte)'*')
            {
                var close = b.AsSpan(i + 2).IndexOf("*/"u8);
                if (close < 0) return spans;
                i += close + 4;
                continue;
            }

            var start = i;
            var inString = false;
            var argsStart = -1;
            var lastClose = -1;
            for (; i < b.Length; i++)
            {
                var c = b[i];
                if (inString) { if (c == (byte)'\'') inString = false; continue; }
                if (c == (byte)'\'') { inString = true; continue; }
                if (c == (byte)'/' && i + 1 < b.Length && b[i + 1] == (byte)'*')
                {
                    var close = b.AsSpan(i + 2).IndexOf("*/"u8);
                    if (close < 0) return spans;
                    i += close + 3;
                    continue;
                }
                if (c == (byte)'(' && argsStart < 0) argsStart = i + 1;
                else if (c == (byte)')') lastClose = i;
                else if (c == (byte)';') break;
            }
            if (i >= b.Length) return spans; // cut off mid-statement
            var end = ++i;

            if (b[start] != (byte)'#')
            {
                var word = Encoding.ASCII.GetString(b, start, (argsStart > 0 ? argsStart - 1 : end - 1) - start).Trim();
                if (word == "DATA") inData = true;
                else if (word == "ENDSEC" && inData) { complete = true; return spans; }
                continue;
            }
            if (!inData || argsStart < 0 || lastClose < argsStart) continue;

            var p = start + 1;
            long id = 0;
            while (p < argsStart && b[p] >= (byte)'0' && b[p] <= (byte)'9') id = id * 10 + (b[p++] - (byte)'0');
            while (p < argsStart && b[p] is (byte)' ' or (byte)'=' or (byte)'\r' or (byte)'\n' or (byte)'\t') p++;
            var keyword = Encoding.ASCII.GetString(b, p, argsStart - 1 - p).Trim().ToUpperInvariant();
            spans.Add(new Span(id, keyword, start, end, argsStart, lastClose));
        }
        return spans;
    }
}
