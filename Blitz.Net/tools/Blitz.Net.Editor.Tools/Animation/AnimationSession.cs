using System.Numerics;
using Blitz.Net.Animation;
using Blitz.Net.Editor.Tools.Tilemap;
using Blitz.Net.Scene;

namespace Blitz.Net.Editor.Tools.Animation;

/// <summary>
/// Clip edits on an <see cref="AnimationPlayer"/> as undoable commands. Each edit mutates the live clips (so views keep
/// their references during a drag), then records the before/after JSON of the player's <c>"clips"</c> key as one
/// <see cref="SetPropertyCommand"/>. Undo and redo reload the clips from that JSON.
/// </summary>
public static class TimelineOps
{
    /// <summary>The serialized clips of a player.</summary>
    public static string ClipsJson(AnimationPlayer player) => TileEditCommands.Get(player, "clips", "[]");

    /// <summary>Applies <paramref name="mutate"/> and pushes one undo step (nothing when the clips did not change).</summary>
    public static bool Edit(SceneDocument doc, AnimationPlayer player, Action<AnimationPlayer> mutate, long mergeId = 0)
    {
        string before = ClipsJson(player);
        mutate(player);
        return Commit(doc, player, before, mergeId);
    }

    /// <summary>Records an edit that already happened (for example a finished key drag) against <paramref name="before"/>.</summary>
    public static bool Commit(SceneDocument doc, AnimationPlayer player, string before, long mergeId = 0)
    {
        string after = ClipsJson(player);
        if (after == before) return false;
        doc.Undo.Push(new SetPropertyCommand(doc, player, "clips", before, after, mergeId));
        doc.NotifyChanged(SceneChangeKind.Properties, player);
        return true;
    }

    /// <summary>Path of <paramref name="target"/> relative to <paramref name="root"/> ("" for the root itself).</summary>
    public static string RelativePath(Node root, Node target)
    {
        if (target == root) return "";
        var parts = new List<string>();
        for (var n = target; n != null && n != root; n = n.Parent) parts.Add(n.Name);
        parts.Reverse();
        return string.Join('/', parts);
    }

    /// <summary>The track for (path, property), created when missing.</summary>
    public static PropertyTrack EnsureTrack(AnimationClip clip, string path, string property, TrackValueKind kind)
    {
        var t = clip.Tracks.OfType<PropertyTrack>().FirstOrDefault(x => x.NodePath == path && x.Property == property);
        if (t != null) return t;
        t = new PropertyTrack(path, property, kind);
        clip.Tracks.Add(t);
        return t;
    }

    /// <summary>Rounds a time to the nearest frame at <paramref name="fps"/> (no snapping when fps ≤ 0).</summary>
    public static float Snap(float time, float fps) => fps > 0 ? MathF.Round(time * fps) / fps : time;

    /// <summary>Keys a property of <paramref name="target"/> with its current value. Creates the clip and track as needed.</summary>
    public static PropertyKey? KeyCurrentValue(AnimationPlayer player, string clipName, Node target, string property, float time)
    {
        var binding = PropertyBindings.Resolve(target, property);
        if (binding == null) return null;
        var clip = player.GetClip(clipName) ?? player.Add(new AnimationClip(clipName) { Loop = LoopMode.Loop });
        var track = EnsureTrack(clip, RelativePath(player.RootNode, target), property, binding.Kind);
        var value = binding.Get();
        var ease = track.Keys.FirstOrDefault(k => MathF.Abs(k.Time - time) < 1e-4f).Ease;
        track.Key(time, value, ease);
        track.Unbind();
        return new PropertyKey(time, value, ease);
    }

    /// <summary>Moves keys by <paramref name="delta"/> seconds (snapped, clamped at 0). Keys are (track, index) pairs.</summary>
    public static void MoveKeys(AnimationClip clip, IReadOnlyList<(int Track, int Key)> keys, float delta, float fps)
    {
        foreach (var group in keys.GroupBy(k => k.Track))
        {
            if (clip.Tracks.ElementAtOrDefault(group.Key) is not PropertyTrack t) continue;
            foreach (var (_, ki) in group)
            {
                var k = t.Keys[ki];
                t.Keys[ki] = k with { Time = MathF.Max(0, Snap(k.Time + delta, fps)) };
            }
            t.SortKeys();
        }
    }

    public static void DeleteKeys(AnimationClip clip, IEnumerable<(int Track, int Key)> keys)
    {
        foreach (var group in keys.GroupBy(k => k.Track))
            if (clip.Tracks.ElementAtOrDefault(group.Key) is PropertyTrack t)
                foreach (var ki in group.Select(g => g.Key).OrderDescending()) t.Keys.RemoveAt(ki);
    }

    public static void SetEase(AnimationClip clip, IEnumerable<(int Track, int Key)> keys, Ease ease)
    {
        foreach (var (ti, ki) in keys)
            if (clip.Tracks.ElementAtOrDefault(ti) is PropertyTrack t && ki < t.Keys.Count) t.Keys[ki] = t.Keys[ki] with { Ease = ease };
    }

    /// <summary>A clip name not used by the player ("clip", "clip2"…).</summary>
    public static string UniqueClipName(AnimationPlayer player, string stem)
    {
        if (player.GetClip(stem) == null) return stem;
        for (int i = 2; ; i++) if (player.GetClip(stem + i) == null) return stem + i;
    }

    /// <summary>Renames a clip by rebuilding it (names are immutable on <see cref="AnimationClip"/>), keeping its order.</summary>
    public static void RenameClip(AnimationPlayer player, string from, string to)
    {
        if (player.GetClip(from) == null || player.GetClip(to) != null) return;
        // Rebuild every clip from JSON so the order is kept (clip names are immutable).
        var array = (System.Text.Json.Nodes.JsonArray)System.Text.Json.Nodes.JsonNode.Parse(ClipsJson(player))!;
        foreach (var c in array) if ((string?)c!["name"] == from) c["name"] = to;
        using var doc = System.Text.Json.JsonDocument.Parse(array.ToJsonString());
        player.ReadClips(doc.RootElement);
    }
}

/// <summary>
/// What the timeline is editing: the <see cref="AnimationPlayer"/>, its clip and the playhead, plus the snap rate.
/// Shared with the bone posing tool so it can key poses at the playhead.
/// </summary>
public sealed class AnimationSession
{
    private float _time;

    public AnimationPlayer? Player { get; private set; }
    public string? ClipName { get; set; }
    public AnimationClip? Clip => ClipName != null ? Player?.GetClip(ClipName) : null;
    /// <summary>Playhead in seconds.</summary>
    public float Time { get => _time; set { _time = MathF.Max(0, value); } }
    /// <summary>Key snapping rate (frames per second).</summary>
    public float Fps { get; set; } = 30;

    public event Action? Changed;

    public void NotifyChanged() => Changed?.Invoke();

    /// <summary>
    /// Picks the player for the current selection: the selected player, a player child of the selection, a player whose
    /// root contains the selection, the previous player if still in the scene, or the scene's first player.
    /// </summary>
    public AnimationPlayer? Resolve(EditorContext ctx)
    {
        var root = ctx.SceneRoot;
        if (root == null) return Set(null);
        var sel = ctx.Selection.Primary;
        var players = (root is AnimationPlayer rp ? new[] { rp } : []).Concat(root.FindChildren<AnimationPlayer>()).ToList();
        AnimationPlayer? pick = sel as AnimationPlayer
            ?? sel?.Children.OfType<AnimationPlayer>().FirstOrDefault()
            ?? players.FirstOrDefault(p => sel != null && (sel == p.RootNode || sel.IsDescendantOf(p.RootNode)) && p.Clips.Count > 0)
            ?? (Player != null && players.Contains(Player) ? Player : null)
            ?? players.FirstOrDefault();
        return Set(pick);
    }

    private AnimationPlayer? Set(AnimationPlayer? p)
    {
        if (p != Player)
        {
            Player = p;
            ClipName = p?.Current?.Name ?? p?.Autoplay ?? p?.Clips.FirstOrDefault()?.Name;
            _time = 0;
        }
        else if (p != null && (ClipName == null || p.GetClip(ClipName) == null)) ClipName = p.Clips.FirstOrDefault()?.Name;
        return p;
    }

    /// <summary>Evaluates the clip at the playhead on the edited scene (live preview in the viewport).</summary>
    public void Preview(EditorContext ctx)
    {
        if (Player == null || ClipName == null || Player.GetClip(ClipName) is not { } clip) return;
        if (Player.Current != clip) Player.SetCurrent(ClipName);
        foreach (var t in clip.Tracks.OfType<PropertyTrack>()) t.Unbind(); // nodes may have been re-created by undo
        Player.Seek(Time);
        ctx.Document?.NotifyChanged(SceneChangeKind.Properties, null);
    }

    /// <summary>
    /// Keys <paramref name="properties"/> of <paramref name="target"/> at the playhead with its current value (one undo step).
    /// Creates a "pose" clip when the player has none.
    /// </summary>
    public bool Key(EditorContext ctx, Node target, params string[] properties)
    {
        if (ctx.Document is not { } doc) return false;
        var player = Player ?? Resolve(ctx);
        if (player == null) { ctx.Host?.SetStatus("Add an AnimationPlayer to the scene to key poses."); return false; }
        ClipName ??= player.Clips.FirstOrDefault()?.Name ?? "pose";
        string clip = ClipName;
        bool ok = TimelineOps.Edit(doc, player, p => { foreach (var prop in properties) TimelineOps.KeyCurrentValue(p, clip, target, prop, Time); });
        Changed?.Invoke();
        return ok;
    }
}
