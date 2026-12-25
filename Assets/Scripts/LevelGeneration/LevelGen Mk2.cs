using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

// Put this on a Grid. Unity supplies the Grid component if it is missing.
[RequireComponent(typeof(Grid))]
[DisallowMultipleComponent]
public sealed class LevelGen : MonoBehaviour {
    private enum Layout { Linear, Maze, Dungeon }

    // SerializeField shows a private variable in the Inspector; Range adds a slider.
    // Header and Tooltip only make the Inspector easier to read.
    [Header("Terrain (drag a Tile or RuleTile here)")]
    [Tooltip("Used for walls, corridors and ledges. Try TronWhiteRuleTile.")]
    [SerializeField] private TileBase groundTile;
    // Turn this off when a menu or another script will decide when to generate.
    [SerializeField] private bool generateOnPlay = true;

    [Header("Layout")]
    [SerializeField] private Layout layout;
    [SerializeField, Delayed] private int seed = 10_000_042;
    [SerializeField, Range(1, 40)] private int roomCount = 5;
    [Tooltip("Doorways fit the shared wall. Platformer climbs need at least eight tiles.")]
    [SerializeField, Range(2, 16)] private int corridorWidth = 3;
    [Tooltip("Extra tiles beyond the two wall tiles between maximum room footprints.")]
    [SerializeField, Range(0, 64)] private int corridorSpacing = 3;

    [Header("Room interior bounds (tiles)")]
    [SerializeField, Range(8, 80)] private int minWidth = 16;
    [SerializeField, Range(8, 80)] private int maxWidth = 28;
    [SerializeField, Range(6, 56)] private int minHeight = 10;
    [SerializeField, Range(6, 56)] private int maxHeight = 16;

    [Header("Ledges")]
    [Tooltip("Empty tiles between three-tile ledge candidates.")]
    [SerializeField, Range(0, 40)] private int horizontalSpacing = 3;
    [Tooltip("Distance in tiles between rows.")]
    [SerializeField, Range(2, 32)] private int verticalSpacing = 4;
    [Tooltip("Percent of eligible ledges to keep, on average.")]
    [SerializeField, Range(0, 100)] private int ledgeDensity = 80;

    // This remembers the Tilemap made for this play session, not an authored scene asset.
    [System.NonSerialized] private Tilemap preview;

    // Unity calls Start when Play begins. Use the same generator as the manual menu.
    private void Start() {
        if (generateOnPlay) GeneratePreview();
    }

    private const int MinSeed = 10_000_000;
    private const int MaxSeed = 99_999_999;

    private static int NormalizeSeed(int value) {
        if (value >= MinSeed && value <= MaxSeed) return value;
        return MinSeed + (int)(System.Math.Abs((long)value) % (MaxSeed - MinSeed + 1));
    }

#if UNITY_EDITOR
    private static readonly System.Random seedPicker = new System.Random();

    private static int NextSeed(int current) {
        // Skip the current seed without changing Unity's global random state.
        int candidate = seedPicker.Next(MinSeed, MaxSeed);
        return candidate >= NormalizeSeed(current) ? candidate + 1 : candidate;
    }

    internal void ResetMap() {
        if (!Application.IsPlaying(gameObject)) return;
        seed = NextSeed(seed);
        GeneratePreview();
    }
#endif

    // Keep values legal, including when a minimum slider moves above its maximum.
    private void OnValidate() {
        seed = NormalizeSeed(seed);
        roomCount = Mathf.Clamp(roomCount, 1, 40);
        minWidth = Mathf.Clamp(minWidth, 8, 80);
        maxWidth = Mathf.Clamp(maxWidth, minWidth, 80);
        minHeight = Mathf.Clamp(minHeight, 6, 56);
        maxHeight = Mathf.Clamp(maxHeight, minHeight, 56);
        horizontalSpacing = Mathf.Clamp(horizontalSpacing, 0, 40);
        verticalSpacing = Mathf.Clamp(verticalSpacing, 2, 32);
        corridorWidth = Mathf.Clamp(corridorWidth, 2, 16);
        corridorSpacing = Mathf.Clamp(corridorSpacing, 0, 64);
        ledgeDensity = Mathf.Clamp(ledgeDensity, 0, 100);
    }

    // This adds a manual command to the component menu. Moving a slider does not rebuild.
    [ContextMenu("Generate Preview (Play Mode)")]
    public void GeneratePreview() {
        if (!Application.IsPlaying(gameObject) || groundTile == null) {
            Debug.LogWarning("Enter Play Mode and assign a Ground Tile on the scene Grid.", this);
            return;
        }

        OnValidate();
        // No scene Tilemap field or lookup. Only this instance's runtime child is writable.
        // Create a preview Tilemap once, then reuse that same child on every rebuild.
        if (preview == null) {
            var child = new GameObject("LevelGen Preview");
            child.transform.SetParent(transform, false);
            int ground = LayerMask.NameToLayer("Ground");
            child.layer = ground >= 0 ? ground : gameObject.layer;
            preview = child.AddComponent<Tilemap>();
            child.AddComponent<TilemapRenderer>();
            child.AddComponent<TilemapCollider2D>();
        }

        var manager = GetComponent<GameManager>();
        if (manager == null) manager = GameManager.Instance;
        bool topDown = manager != null && manager.movementControls == GameManager.MovementControls.TopDown;
        var open = new HashSet<Vector2Int>();
        var platforms = new HashSet<Vector2Int>();
        BuildMap(topDown, open, platforms);

        // Wrap the union of rooms and passages so later walls cannot reseal doors.
        var solid = new HashSet<Vector2Int>(platforms);
        foreach (var cell in open) {
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++) {
                    var neighbour = cell + new Vector2Int(dx, dy);
                    if (!open.Contains(neighbour)) solid.Add(neighbour);
                }
        }

        // Clear only the generated child, then give Unity one terrain tile at each solid coordinate.
        // A RuleTile uses its neighbors to choose the sprite for each placed tile.
        preview.ClearAllTiles();
        foreach (var cell in solid)
            preview.SetTile(new Vector3Int(cell.x, cell.y, 0), groundTile);
    }

    private void BuildMap(bool topDown, HashSet<Vector2Int> open, HashSet<Vector2Int> platforms) {
        var rooms = new List<Vector2Int>();
        var parents = new List<int>();
        Plan(rooms, parents, topDown);
        var sizes = new System.Random(seed);
        var doors = new System.Random(seed ^ 12345);
        var ledges = new System.Random(seed ^ 67890);
        var bounds = new RectInt[roomCount];
        var clear = new HashSet<Vector2Int>();
        int floorOffset = -1;
        for (int i = 0; i < roomCount; i++) {
            int width = sizes.Next(minWidth, maxWidth + 1);
            int height = sizes.Next(minHeight, maxHeight + 1);
            if (layout != Layout.Linear && (i == 0 || topDown)) floorOffset = -height / 2;
            var room = new RectInt(rooms[i].x - width / 2, rooms[i].y + floorOffset, width, height);
            bounds[i] = room;
            foreach (var p in room.allPositionsWithin) open.Add(p);
            if (topDown) {
                // A central cross links offset doorways even at full ledge density.
                Reserve(clear, rooms[i].x - 1, room.yMin, 2, height);
                Reserve(clear, room.xMin, rooms[i].y - 1, width, 2);
            } else {
                Reserve(clear, room.xMin, room.yMin, width, Mathf.Min(height, Mathf.Max(3, corridorWidth)));
            }
        }
        for (int i = 1; i < roomCount; i++) {
            var a = bounds[parents[i]];
            var b = bounds[i];
            if (a.xMax <= b.xMin || b.xMax <= a.xMin) {
                if (a.xMin > b.xMin) (a, b) = (b, a);
                int low = Mathf.Max(a.yMin, b.yMin);
                int high = Mathf.Min(a.yMax, b.yMax);
                int width = Mathf.Min(corridorWidth, high - low);
                int y = topDown ? doors.Next(low, high - width + 1) : low;
                Reserve(open, a.xMax, y, b.xMin - a.xMax, width);
                if (topDown) Reserve(clear, a.xMin, y, b.xMax - a.xMin, width);
            } else {
                if (a.yMin > b.yMin) (a, b) = (b, a);
                int left = Mathf.Max(a.xMin, b.xMin);
                int right = Mathf.Min(a.xMax, b.xMax);
                if (topDown) {
                    int width = Mathf.Min(corridorWidth, right - left);
                    int x = doors.Next(left, right - width + 1);
                    Reserve(open, x, a.yMax, width, b.yMin - a.yMax);
                    Reserve(clear, x, a.yMin, width, b.yMax - a.yMin);
                } else {
                    // Mirror successive climbs so even short rows break a straight fall.
                    int row = (floorOffset - b.yMin) / (b.yMin - a.yMin);
                    ConnectFloors(a, b, row % 2 != 0, open, clear, platforms);
                }
            }
        }
        foreach (var room in bounds) {
            int first = layout == Layout.Linear ? Mathf.Min(corridorWidth, room.height) : 3;
            for (int y = room.yMin + first; y < room.yMax - 2; y += verticalSpacing) {
                for (int x = room.xMin + 1; x + 2 < room.xMax - 1; x += 3 + horizontalSpacing) {
                    if (clear.Contains(new Vector2Int(x, y)) || clear.Contains(new Vector2Int(x + 1, y))
                        || clear.Contains(new Vector2Int(x + 2, y))) continue;
                    if (ledges.Next(100) < ledgeDensity) Reserve(platforms, x, y, 3, 1);
                }
            }
        }
    }

    private static void Reserve(HashSet<Vector2Int> cells, int x, int y, int width, int height) {
        for (int dx = 0; dx < width; dx++)
            for (int dy = 0; dy < height; dy++)
                cells.Add(new Vector2Int(x + dx, y + dy));
    }

    private void ConnectFloors(RectInt lower, RectInt upper, bool mirror, HashSet<Vector2Int> open,
        HashSet<Vector2Int> clear, HashSet<Vector2Int> platforms) {
        // Two landing tiles per side plus a four-tile opening for turning and jumping.
        int centre = lower.xMin + lower.width / 2;
        int width = Mathf.Clamp(corridorWidth, 8, Mathf.Min(lower.width, upper.width));
        int left = centre - width / 2;
        int right = left + width;
        Reserve(open, left, lower.yMax, width, upper.yMin - lower.yMax);
        Reserve(clear, left - 2, lower.yMin, width + 4, lower.height);

        int floor = upper.yMin - 1;
        Reserve(platforms, left, floor, centre - 2 - left, 1);
        Reserve(platforms, centre + 2, floor, right - centre - 2, 1);
        // Alternate landings with two tiles of rise. Shift the gap periodically so
        // a missed jump cannot drop through a straight shaft spanning many rooms.
        for (int y = floor - 2; y >= lower.yMin + 1; y -= 2) {
            int step = (floor - y) / 2;
            bool onLeft = (step % 2 == 0) != mirror;
            if (step == 1 || y == lower.yMin + 1) {
                // Keep the approach at each floor open on both sides.
                Reserve(platforms, onLeft ? centre - 2 : centre, y, 2, 1);
                continue;
            }
            // Every third landing reaches the centre. Never close the gap to the first step.
            bool inner = step % 3 == 1 && y > lower.yMin + 3;
            int gap = inner ? 0 : 2;
            if (onLeft) Reserve(platforms, left, y, centre - gap - left, 1);
            else Reserve(platforms, centre + gap, y, right - centre - gap, 1);
        }
    }

    // Pick the room positions and their connections. This step does not paint any tiles.
    private void Plan(List<Vector2Int> rooms, List<int> parents, bool topDown) {
        // Reserve enough space for the largest room, its walls, and the gap to the next room.
        int pitchX = maxWidth + corridorSpacing + 2;
        int pitchY = maxHeight + corridorSpacing + 2;
        // Whole pairs of steps keep landings aligned on successive floors.
        if (!topDown) pitchY = (pitchY + 3) / 4 * 4;
        int columns = layout == Layout.Linear ? roomCount : Mathf.CeilToInt(Mathf.Sqrt(roomCount));
        var random = new System.Random(seed);
        var stack = new Stack<int>();
        var seen = new HashSet<int>();
        var order = new List<int>();
        for (int i = 0; i < roomCount; i++) {
            int slot = i;
            // Linear starts with the simplest rule: attach this room to the previous one.
            int parent = i - 1;
            if (layout == Layout.Maze && i > 0) {
                // Random depth-first search with backtracking on the occupied slots.
                var choices = new List<int>();
                while (choices.Count == 0) {
                    parent = stack.Peek();
                    int current = order[parent];
                    if (current % columns > 0) choices.Add(current - 1);
                    if (current % columns < columns - 1) choices.Add(current + 1);
                    choices.Add(current - columns);
                    choices.Add(current + columns);
                    choices.RemoveAll(n => n < 0 || n >= roomCount || seen.Contains(n));
                    // At a dead end, step back until a previously visited room has a free neighbor.
                    if (choices.Count == 0) stack.Pop();
                }
                slot = choices[random.Next(choices.Count)];
            }
            else if (layout == Layout.Dungeon && i >= columns) {
                // A horizontal spine with a branch down each column.
                parent = i - columns;
            }

            seen.Add(slot);
            order.Add(slot);
            stack.Push(i);
            rooms.Add(new Vector2Int(slot % columns * pitchX, -(slot / columns) * pitchY));
            parents.Add(parent);
        }
    }

}

#if UNITY_EDITOR
[UnityEditor.CustomEditor(typeof(LevelGen))]
[UnityEditor.CanEditMultipleObjects]
public sealed class LevelGenEditor : UnityEditor.Editor {
    public override void OnInspectorGUI() {
        DrawDefaultInspector();
        var generator = (LevelGen)target;
        using (new UnityEditor.EditorGUI.DisabledScope(targets.Length != 1 || !Application.IsPlaying(generator.gameObject))) {
            if (GUILayout.Button("Reset Map")) {
                generator.ResetMap();
                serializedObject.Update();
                Repaint();
            }
        }
    }
}
#endif
