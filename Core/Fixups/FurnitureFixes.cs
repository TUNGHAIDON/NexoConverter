using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;

namespace NexoConverter.Core;

/// <summary>
/// Furniture placed on the floor (limited_placing.floor: true) gets barriers on the blocks its model fills, so it can be
/// broken, and can be rotated (sneak + right click). ItemsAdder's solid: false gives no barrier at all, and its hitbox
/// sizes are not placed where Nexo shows the model. ItemsAdder furniture that does not say where it can be placed gets
/// limited_placing from its model first (Nexo needs it to lay item frame models on the floor). Converted items only (items/itemsadder, items/oraxen_items);
/// barriers an Oraxen author wrote are already Nexo's and stay.
/// </summary>
public sealed class FurnitureBarriersFixup : IFixup
{
    public string Id => "item.furniture-barriers";
    public FixupGroup Group => FixupGroup.Items;
    public string Description => "Give furniture placed on the floor barriers that match its model, and make it rotatable";

    public void Apply(FixupContext ctx)
    {
        if (!ItemFixUtil.HasItems(ctx)) return;
        var roots = ItemFixUtil.PackRoots(ctx);
        int count = 0;
        foreach (var sub in new[] { "itemsadder", "oraxen_items" })
            foreach (var f in ItemFixUtil.ItemFiles(Path.Combine(ctx.Root, "items", sub)))
            {
                ctx.Ct.ThrowIfCancellationRequested();
                YMap y;
                try { y = YamlIO.Load(f); } catch { continue; }
                bool changed = false;
                foreach (var (id, item) in Nodes.ChildMaps(y))
                {
                    if (Nodes.Map(item, "Mechanics", "furniture") is not YMap fn) continue;
                    var model = Nodes.GetString(item, null, "Pack", "model");
                    if (sub == "itemsadder" && AddPlacing(fn, model, roots)) changed = true;
                    if (!Nodes.GetBool(fn, false, "limited_placing", "floor")) continue;
                    if (!Fix(fn, model, roots, keepBarriers: sub == "oraxen_items")) continue;
                    changed = true;
                    count++;
                    lock (ctx.Records) ctx.Records.Add(new FixRecord(Id, FileUtil.Rel(ctx.Root, f), $"{id}: barriers from the model"));
                }
                if (changed) YamlIO.Save(y, f);
            }
        if (count > 0) ctx.Log.Info($"Fitted the barriers of {count} floor furniture item(s) to their models (sneak + right click rotates them)");
    }

    /// <summary>No placeable_on in the ItemsAdder config: armor stands stand on the floor; an item frame model turned by 90
    /// degrees lies on the floor, one that is not hangs on a wall (picture frames).</summary>
    private static bool AddPlacing(YMap fn, string? model, List<string> roots)
    {
        if (fn.ContainsKey("limited_placing")) return false;
        bool wall = false;
        if (Transform(Nodes.Map(fn, "properties")) == "FIXED")
        {
            if (model == null || LoadModel(model, "FIXED", roots).Display is not { } display) return false;
            wall = MathF.Abs(MathF.Abs(Vec(display["rotation"], 0).X) - 90) > 45;
        }
        fn["limited_placing"] = new YMap { ["roof"] = false, ["wall"] = wall, ["floor"] = !wall };
        // Nexo turns FIXED furniture to the surface itself now; ItemsAdder's legacy turn would lay it on its side
        if (Nodes.GetString(fn, null, "properties", "right_rotation") == "0.707,0,0,-0.707") Nodes.Map(fn, "properties")!.Remove("right_rotation");
        return true;
    }

    private static string Transform(YMap? props) => (Nodes.GetString(props, null, "display_transform") ?? "NONE").ToUpperInvariant();

    private static bool Fix(YMap fn, string? model, List<string> roots, bool keepBarriers)
    {
        var hitbox = Nodes.MapOrCreate(fn, "hitbox");
        // shulker and ghast hitboxes are solid already
        if (new[] { "shulker", "shulkers", "ghast", "ghasts" }.Any(hitbox.ContainsKey)) return false;
        bool has = hitbox.ContainsKey("barrier") || hitbox["barriers"] is List<object?> { Count: > 0 };
        if (!has || !keepBarriers)
        {
            var cells = model == null ? null : ModelCells(model, Nodes.Map(fn, "properties"), roots);
            if (cells == null && !has) cells = new() { (0, 0, 0) };
            if (cells != null)
            {
                hitbox.Remove("interaction");
                hitbox.Remove("interactions");
                hitbox["barriers"] = cells.Select(c => (object?)$"{c.X},{c.Y},{c.Z}").ToList();
                LiftLights(fn, cells);
                // Nexo rounds barriers to whole blocks: at 45 degrees a wide set no longer lies under the model
                if (cells.Any(c => c.X != 0 || c.Z != 0) && !fn.ContainsKey("restricted_rotation")) fn["restricted_rotation"] = "VERY_STRICT";
            }
        }
        // sneaking: a plain right click stays free for seats, storage and lights
        if (!fn.ContainsKey("rotatable")) fn["rotatable"] = new YMap { ["rotatable"] = true, ["on_sneak"] = true };
        return true;
    }

    /// <summary>Nexo drops a light inside a barrier: it moves to the first free block above.</summary>
    private static void LiftLights(YMap fn, List<(int X, int Y, int Z)> cells)
    {
        if (fn["lights"] is not List<object?> lights) return;
        for (int i = 0; i < lights.Count; i++)
        {
            var parts = (Nodes.Str(lights[i]) ?? "").Split(' ', 2);
            var p = parts[0].Split(',');
            if (p.Length != 3 || !int.TryParse(p[0], out var x) || !int.TryParse(p[1], out var ly) || !int.TryParse(p[2], out var z)) continue;
            while (cells.Contains((x, ly, z))) ly++;
            lights[i] = $"{x},{ly},{z}" + (parts.Length > 1 ? " " + parts[1] : "");
        }
    }

    /// <summary>Elements and display transform of a model, taken from its parents when it has none of its own.</summary>
    private static (JsonArray? Elements, JsonObject? Display) LoadModel(string model, string transform, List<string> roots)
    {
        JsonArray? elements = null;
        JsonObject? display = null;
        string? next = model;
        for (int depth = 0; next != null && depth < 16; depth++)
        {
            int c = next.IndexOf(':');
            string rel = Path.Combine("assets", c < 0 ? "minecraft" : next[..c], "models", next[(c + 1)..] + ".json");
            var file = roots.Select(r => Path.Combine(r, rel)).FirstOrDefault(File.Exists);
            if (file == null) break;
            try
            {
                if (PackJson.Parse(File.ReadAllText(file)) is not JsonObject o) break;
                elements ??= o["elements"] as JsonArray;
                display ??= (o["display"] as JsonObject)?[transform.ToLowerInvariant()] as JsonObject;
                next = (string?)o["parent"];
            }
            catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or IOException) { break; }
        }
        return (elements, display);
    }

    /// <summary>Blocks (Nexo barrier offsets) the model fills when it stands on the floor; null if the model has no readable elements.</summary>
    internal static List<(int X, int Y, int Z)>? ModelCells(string model, YMap? props, List<string> roots)
    {
        string transform = Transform(props);
        var (elements, display) = LoadModel(model, transform, roots);
        if (elements == null || elements.Count == 0) return null;

        // The client's order: model -> display transform -> half turn of item displays -> Nexo's properties -> entity pitch.
        // Nexo lays FIXED furniture on the floor with pitch -90 (feet on the floor); the others hang in the block's centre.
        bool isFixed = transform == "FIXED";
        const float deg = MathF.PI / 180;
        Vector3 rot = Vec(display?["rotation"], 0) * deg;
        var m = Matrix4x4.CreateTranslation(-0.5f, -0.5f, -0.5f)
            * Matrix4x4.CreateScale(Vec(display?["scale"], 1))
            * Matrix4x4.CreateRotationZ(rot.Z) * Matrix4x4.CreateRotationY(rot.Y) * Matrix4x4.CreateRotationX(rot.X)
            * Matrix4x4.CreateTranslation(Vec(display?["translation"], 0) / 16)
            * Matrix4x4.CreateRotationY(MathF.PI)
            * Matrix4x4.CreateFromQuaternion(Turn(props))
            * Matrix4x4.CreateScale(Prop(props, "scale", isFixed ? 0.5f : 1))
            * Matrix4x4.CreateTranslation(Prop(props, "translation", 0))
            * Matrix4x4.CreateRotationX(isFixed ? -MathF.PI / 2 : 0)
            * Matrix4x4.CreateTranslation(0, isFixed ? 0 : 0.5f, 0);
        var boxes = new List<(Vector3 Lo, Vector3 Hi)>();
        foreach (var e in elements)
        {
            // shortcut: an element's own rotation (at most 45 degrees) is ignored, add it if a tilted model gets wrong barriers
            Vector3 a = Vec(e?["from"], 0) / 16, b = Vec(e?["to"], 0) / 16, lo = new(float.MaxValue), hi = new(float.MinValue);
            for (int i = 0; i < 8; i++)
            {
                var p = Vector3.Transform(new Vector3((i & 1) == 0 ? a.X : b.X, (i & 2) == 0 ? a.Y : b.Y, (i & 4) == 0 ? a.Z : b.Z), m);
                // BlockLocation.groundRotate: a barrier's z runs against the world's at yaw 0; +0.5: block n spans n..n+1
                p = new Vector3(p.X + 0.5f, p.Y, 0.5f - p.Z);
                lo = Vector3.Min(lo, p);
                hi = Vector3.Max(hi, p);
            }
            boxes.Add((lo, hi));
        }
        Vector3 min = boxes.Select(b => b.Lo).Aggregate(Vector3.Min), max = boxes.Select(b => b.Hi).Aggregate(Vector3.Max);
        var (x0, x1) = Range(min.X, max.X);
        var (_, y1) = Range(min.Y, max.Y);
        var (z0, z1) = Range(min.Z, max.Z);
        var cells = new List<(int X, int Y, int Z)>();
        for (int x = x0; x <= x1; x++)
            for (int y = 0; y <= Math.Max(0, y1); y++)
                for (int z = z0; z <= z1; z++)
                    cells.Add((x, y, z));
        // no invisible walls in the open parts (beside a lamp post, under its arm)
        const float eps = 0.03f;
        bool Touched((int X, int Y, int Z) c) => boxes.Any(b => b.Lo.X < c.X + 1 - eps && b.Hi.X > c.X + eps
            && b.Lo.Y < c.Y + 1 - eps && b.Hi.Y > c.Y + eps && b.Lo.Z < c.Z + 1 - eps && b.Hi.Z > c.Z + eps);
        var filled = cells.Where(Touched).ToList();
        // the block it is placed on (seats, lights) belongs to the furniture even when less than half covered
        if (!filled.Contains((0, 0, 0)) && Touched((0, 0, 0))) filled.Insert(0, (0, 0, 0));
        return filled.Count > 0 ? filled : cells;
    }

    /// <summary>Blocks at least half covered by lo..hi; a model thinner than that gets the block around its middle.</summary>
    private static (int First, int Last) Range(float lo, float hi)
    {
        const float eps = 0.001f;
        int first = (int)MathF.Ceiling(lo - 0.5f - eps), last = (int)MathF.Floor(hi - 0.5f + eps);
        if (first <= last) return (first, last);
        int mid = (int)MathF.Floor((lo + hi) / 2);
        return (mid, mid);
    }


    private static Vector3 Vec(JsonNode? n, float def) =>
        n is JsonArray { Count: 3 } a ? new Vector3(Num(a[0], def), Num(a[1], def), Num(a[2], def)) : new Vector3(def);

    private static float Num(JsonNode? n, float def) => n is JsonValue v && v.TryGetValue(out double d) ? (float)d : def;

    /// <summary>right_rotation "x,y,z,w"; no turn without one.</summary>
    private static Quaternion Turn(YMap? props)
    {
        var q = (Nodes.GetString(props, null, "right_rotation") ?? "").Split(',')
            .Select(s => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0).ToArray();
        return q.Length == 4 && q.Any(v => v != 0) ? Quaternion.Normalize(new Quaternion(q[0], q[1], q[2], q[3])) : Quaternion.Identity;
    }

    /// <summary>A Nexo vector property: "x,y,z" or one number for all three.</summary>
    private static Vector3 Prop(YMap? props, string key, float def)
    {
        var p = (Nodes.GetString(props, null, key) ?? "").Split(',')
            .Select(s => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : def).ToArray();
        return p.Length == 3 ? new Vector3(p[0], p[1], p[2]) : new Vector3(p[0]);
    }
}
