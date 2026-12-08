// Assets/Editor/HouseGenerator.cs
// Menu: Tools > ROVR > Generate House
// Builds the ROVR house world: 24 x 20 m, with one room (the study) upstairs, 1 unit = 1 meter.
// Floor plan: rovr-house-floorplan.svg (generated from the same data as this script).
//
//   Entrance hall down the middle; living room and bedroom (with ensuite bathroom) on the west
//   side; kitchen with dining area and a powder room on the east side. Stairs along the hall's east
//   wall lead up into the study, over the north part of the hall: the only room on the second floor.
//
// STAIRS: what you see is 16 steps with nosings and grip ridges; what you touch is one smooth ramp along
// the nosings (a solid wedge), so the body glides up and down instead of bumping over each step.
//
// Every wall, prop, floor and the roof is a solid collider, so a CharacterController can't pass
// through them; the only openings are the door gaps. `Door` objects are trigger markers that
// sit in those gaps and never block movement. Each gap has a door frame and two door leaves,
// swung right open (see BuildDoors).
//
// FURNITURE: uses the Kenney Furniture Kit (CC0, https://kenney.nl/assets/furniture-kit).
// The models live in Assets/Resources/Props/<name>.fbx and the 4th argument of each Prop below
// is the model name (several names joined with '+' build a mixed run, e.g. sink + cabinet).
// Every model gets the same uniform scale (KitScale) so the whole set keeps the kit's real-world
// proportions. If a model is missing, that prop falls back to a coloured blockout box.
//
// How a prop is placed (see BuildKitProp):
//   * (x, z) is the centre of its footprint, y0 is the height above the floor (wall-mounted / stacked).
//   * yaw is the direction the prop FACES: 0 = +Z (north), 90 = +X (east), 180 = -Z (south), 270 = -X (west).
//   * back:true puts the prop against the wall behind it (opposite of the way it faces): it is
//     measured against the actual wall (the baseboard's face) after placing, so it sits flush
//     whatever size the model comes out.
//   * row:true repeats the model along the prop's length to fill it (kitchen runs, shelving).
//   * scale multiplies KitScale for pieces that come out too big or small (toilets, sinks).
//   * sx/sy/sz are the ORIGINAL blockout size: used for the fallback box and as the target run
//     length / depth. The kit models keep their own proportions.
// The prop root carries the tag and ONE solid BoxCollider, so raycasts (FOV grounding, stop-at
// conditions) hit a correctly tagged object, and CollisionCheck sees every mesh as covered.
//
// DOORS: also from the Furniture Kit (doorwayOpen for the frame, the leaf of doorway). A 2 m gap is
// twice one kit door, so each gets a double door: the frame fitted to the gap, and two leaves of the
// kit's own size, folded flat against the wall into the room the door opens into (DoorSwing).
//
// DECOR: potted plants, a cactus and a few small stone statues come from the Kenney Nature Kit
// (CC0), in Assets/Resources/Props/Nature. They are sized by target height in metres. A statue,
// cactus or plant that stands on furniture is placed on that prop's measured top. A missing model
// is skipped with a warning. Baseboards (the "Trim" boxes) run along every wall. All of it is
// tagged Furniture / Wall, so the LLM sees nothing new.
//
// Needs WorldKit.cs alongside it. Optional: drop WallMaterial.mat / FloorMaterial.mat into
// Assets/Resources/Props to override the built-in house colours.
//
// The ground floor's ceiling is the "Roof" group and the study is the "Upstairs" group: disable both to
// look down into the rooms in the Scene view.
using UnityEngine;
using UnityEditor;
using System.Collections.Generic;

public static class HouseGenerator
{
    const float H = WorldKit.WallHeight;
    const float RoofThickness = 0.2f;

    // The stairs and the study. ROVR's HouseRooms (minimap, routes) has the same numbers: change both together.
    const float Upper = H + RoofThickness;                // the second floor's height
    const float StairX0 = 13f, StairX1 = 14.9f;           // up to the hall's east wall
    const float StairZ0 = 7.5f, StairZ1 = 13.9f;          // foot and top of the ramp, rising north
    const float RoomX0 = 9f, RoomX1 = 15f, RoomZ0 = 7.4f, RoomZ1 = 20f; // the study's walls (centre lines)
    const int Risers = 16;                                // 0.2 m each
    const float RailHeight = 1f, RailThickness = 0.08f;

    const string F = "Furniture";
    const string C = "Chair";

    // ---- Kenney Furniture Kit settings -------------------------------------------------------
    // Real metres per native model unit. The kit is drawn ~5x smaller than its file units
    // suggest (a sofa is 9.8 units long and should be ~2 m), so 0.2 gives true-to-life sizes.
    const float KitScale = 0.2f;

    // kitchenCabinet is 4.5 native units tall. Its imported height tells us what unit scale
    // Unity applied on import, so the result is right whatever the FBX import settings are.
    const float KitReferenceHeight = 4.5f;

    // The world yaw a kit model faces when placed with no rotation. The kit's models face -Z
    // (south) in their files, so 180. IF EVERY CHAIR / SOFA / TOILET FACES THE WRONG WAY after
    // generating, change this to 0. Only 0 or 180 make sense.
    const float NativeFrontYaw = 180f;

    // Models whose front is not where NativeFrontYaw says: turned this much more (degrees) inside the prop.
    // The kit's toilet faces 90 degrees off the rest of the kit; without this both toilets came out sideways.
    static readonly Dictionary<string, float> ModelFrontFix = new Dictionary<string, float> { { "toilet", 90f } };

    // Gap between a back:true prop and the wall: the baseboard stands 2 cm proud of the wall.
    const float AgainstWall = 0.02f;

    // A repeated run may stretch or squash each module a little so it fills its length exactly.
    const float MinStretch = 0.9f;
    const float MaxStretch = 1.15f;

    struct Prop
    {
        public string name, tag, model, mat;
        public Vector3 pos, size;
        public float y0, yaw, scale;
        public bool back, row;

        public Prop(string name, string tag, string model, float x, float z, float sx, float sy, float sz, string mat,
                    float y0 = 0f, float yaw = 0f, bool back = false, bool row = false, float scale = 1f)
        {
            this.name = name; this.tag = tag; this.model = model; this.mat = mat;
            this.pos = new Vector3(x, 0f, z); this.size = new Vector3(sx, sy, sz);
            this.y0 = y0; this.yaw = yaw; this.back = back; this.row = row; this.scale = scale;
        }
    }

    [MenuItem("Tools/ROVR/Generate House")]
    static void Generate() => Generate(Vector3.zero);

    // offset shifts the whole world after it's built, so it can sit anywhere without
    // touching any of the coordinates below.
    public static void Generate(Vector3 offset)
    {
        WorldKit.EnsureTags("Wall", "Door", "Chair", "Furniture");

        var root = WorldKit.NewRoot("House");
        BuildFloorAndRoof(root);
        BuildWalls(root);
        BuildUpstairs(root);
        BuildStairs(root);
        BuildProps(root);
        BuildDoors(root);
        BuildLights(root);

        var start = new GameObject("Start").transform;
        start.SetParent(root, false);
        start.localPosition = new Vector3(12f, 0f, 1.5f); // just inside the entrance, facing north

        root.position = offset;
        WorldKit.LinkTeleportDestination("houseDestination", root);
    }

    // WallMaterial / FloorMaterial in Resources/Props win if present; otherwise the house uses
    // its own soft off-white and peach (matching the Kenney kit's look). Only the house does
    // this, so the Maze walls and the Plain are untouched.
    static Material HouseMaterial(string resourceName, string paletteKey)
    {
        var custom = Resources.Load<Material>("Props/" + resourceName);
        return custom != null ? custom : WorldKit.Mat(paletteKey);
    }

    static void BuildFloorAndRoof(Transform root)
    {
        var floorMat = HouseMaterial("FloorMaterial", "HouseFloorOak");
        WorldKit.Box("Floor", null, new Vector3(12f, -0.05f, 10f), new Vector3(24f, 0.1f, 20f), root, floorMat);

        var wallMat = HouseMaterial("WallMaterial", "HouseWallCream");
        // The ground floor's ceiling, open over the stairs. Under the study its top half is the study's floor.
        var roof = WorldKit.Group("Roof", root);
        Slab(roof, "Roof", -0.2f, RoomX0, -0.2f, 20.2f, H, Upper, wallMat);
        Slab(roof, "Roof", RoomX1, 24.2f, -0.2f, 20.2f, H, Upper, wallMat);
        Slab(roof, "Roof", RoomX0, RoomX1, -0.2f, StairZ0, H, Upper, wallMat);
        Slab(roof, "Roof", RoomX0, RoomX1, RoomZ1, 20.2f, H, Upper, wallMat);
        Slab(roof, "Roof", StairX1, RoomX1, StairZ0, StairZ1, H, Upper, wallMat);
        float half = H + RoofThickness / 2f;
        Slab(roof, "Ceiling", RoomX0, StairX0, StairZ0, RoomZ1, H, half, wallMat);
        Slab(roof, "Ceiling", StairX0, RoomX1, StairZ1, RoomZ1, H, half, wallMat);
        Slab(roof, "Upper Floor", RoomX0, StairX0, StairZ0, RoomZ1, half, Upper, floorMat);
        Slab(roof, "Upper Floor", StairX0, RoomX1, StairZ1, RoomZ1, half, Upper, floorMat);
    }

    static void Slab(Transform parent, string name, float x0, float x1, float z0, float z1, float y0, float y1, Material mat)
    {
        WorldKit.Box(name, null, new Vector3((x0 + x1) / 2f, (y0 + y1) / 2f, (z0 + z1) / 2f), new Vector3(x1 - x0, y1 - y0, z1 - z0), parent, mat);
    }

    // The second floor: one room, its roof, and a railing along the open side of the stairwell.
    static void BuildUpstairs(Transform root)
    {
        var upstairs = WorldKit.Group("Upstairs", root);
        var walls = WorldKit.Group("Upper Walls", upstairs);
        WorldKit.Wall(walls, null, RoomX0, RoomZ0, RoomX1, RoomZ0, Upper, H);
        WorldKit.Wall(walls, null, RoomX0, RoomZ1, RoomX1, RoomZ1, Upper, H);
        WorldKit.Wall(walls, null, RoomX0, RoomZ0, RoomX0, RoomZ1, Upper, H);
        WorldKit.Wall(walls, null, RoomX1, RoomZ0, RoomX1, RoomZ1, Upper, H);
        var wallMat = HouseMaterial("WallMaterial", "HouseWallCream");
        foreach (var r in walls.GetComponentsInChildren<Renderer>()) r.sharedMaterial = wallMat;
        AddBaseboards(upstairs, walls, Upper);

        Slab(upstairs, "Upper Roof", RoomX0 - 0.2f, RoomX1 + 0.2f, RoomZ0 - 0.2f, RoomZ1 + 0.2f, Upper + H, Upper + H + RoofThickness, wallMat);

        // Solid from floor to handrail, so nobody slips between the posts.
        var rail = new GameObject("Stairwell Rail") { tag = "Wall" };
        rail.transform.SetParent(upstairs, false);
        float x = StairX0 - RailThickness / 2f, length = StairZ1 - StairZ0;
        var box = rail.AddComponent<BoxCollider>();
        box.center = new Vector3(x, Upper + RailHeight / 2f, (StairZ0 + StairZ1) / 2f);
        box.size = new Vector3(RailThickness, RailHeight, length);
        var parts = new List<CombineInstance>();
        Part(parts, new Vector3(x, Upper + RailHeight - 0.03f, (StairZ0 + StairZ1) / 2f), new Vector3(RailThickness, 0.06f, length));
        for (int i = 0; i <= Risers; i++)
            Part(parts, new Vector3(x, Upper + RailHeight / 2f, Mathf.Lerp(StairZ0 + 0.03f, StairZ1 - 0.03f, i / (float)Risers)), new Vector3(0.04f, RailHeight, 0.04f));
        Combined("Rail Posts", "Wall", parts, rail.transform, WorldKit.Mat("Trim"));
    }

    // Visible: steps with nosings and grip ridges, one mesh per material. Solid: one wedge whose slope runs
    // along the nosings, and a sloping rail on the open side.
    static void BuildStairs(Transform root)
    {
        var stairs = new GameObject("Stairs");
        stairs.transform.SetParent(root, false);
        float rise = Upper / Risers, tread = (StairZ1 - StairZ0) / Risers, width = StairX1 - StairX0, x = (StairX0 + StairX1) / 2f;

        List<CombineInstance> bodies = new List<CombineInstance>(), treads = new List<CombineInstance>(), ridges = new List<CombineInstance>();
        const float board = 0.04f, nosing = 0.03f, ridge = 0.008f;
        for (int i = 1; i < Risers; i++) // the last riser is the edge of the floor above
        {
            float z0 = StairZ0 + i * tread, top = i * rise;
            Part(bodies, new Vector3(x, (top - board) / 2f, z0 + tread / 2f), new Vector3(width, top - board, tread));
            Part(treads, new Vector3(x, top - board / 2f, z0 + (tread - nosing) / 2f), new Vector3(width, board, tread + nosing));
            for (int k = 0; k < 3; k++)
                Part(ridges, new Vector3(x, top + ridge / 2f, z0 + 0.02f + k * 0.05f), new Vector3(width - 0.2f, ridge, 0.02f));
        }
        Combined("Step Risers", null, bodies, stairs.transform, HouseMaterial("WallMaterial", "HouseWallCream"));
        Combined("Step Treads", null, treads, stairs.transform, HouseMaterial("FloorMaterial", "HouseFloorOak"));
        Combined("Step Ridges", null, ridges, stairs.transform, WorldKit.Mat("Trim"));

        Solid(stairs, Prism("Stair Ramp", StairX0, StairX1, new Vector2(StairZ0, 0f), new Vector2(StairZ1, 0f), new Vector2(StairZ1, Upper)));
        WorldKit.Label(stairs, "stairs");

        var rail = new GameObject("Stair Rail") { tag = "Wall" };
        rail.transform.SetParent(root, false);
        Solid(rail, Prism("Stair Rail", StairX0, StairX0 + RailThickness, new Vector2(StairZ0, 0f), new Vector2(StairZ1, Upper),
                          new Vector2(StairZ1, Upper + RailHeight), new Vector2(StairZ0, RailHeight)));
        var posts = new List<CombineInstance>();
        float railX = StairX0 + RailThickness / 2f, slope = Mathf.Atan2(Upper, StairZ1 - StairZ0) * Mathf.Rad2Deg;
        Part(posts, new Vector3(railX, Upper / 2f + RailHeight - 0.035f, (StairZ0 + StairZ1) / 2f),
             new Vector3(RailThickness, 0.06f, new Vector2(Upper, StairZ1 - StairZ0).magnitude), Quaternion.Euler(-slope, 0f, 0f));
        for (int i = 0; i < Risers; i++)
        {
            float z = StairZ0 + (i + 0.5f) * tread, foot = i * rise, head = (i + 0.5f) * rise + RailHeight - 0.04f;
            Part(posts, new Vector3(railX, (foot + head) / 2f, z), new Vector3(0.04f, head - foot, 0.04f));
        }
        Combined("Rail Posts", "Wall", posts, rail.transform, WorldKit.Mat("Trim"));
    }

    static Mesh cube;

    static void Part(List<CombineInstance> parts, Vector3 center, Vector3 size, Quaternion? turn = null)
    {
        if (cube == null) cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        parts.Add(new CombineInstance { mesh = cube, transform = Matrix4x4.TRS(center, turn ?? Quaternion.identity, size) });
    }

    static void Combined(string name, string tag, List<CombineInstance> parts, Transform parent, Material mat)
    {
        var mesh = new Mesh { name = name };
        mesh.CombineMeshes(parts.ToArray(), true, true);
        var go = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
        if (tag != null) go.tag = tag;
        go.transform.SetParent(parent, false);
        go.GetComponent<MeshFilter>().sharedMesh = mesh;
        go.GetComponent<MeshRenderer>().sharedMaterial = mat;
    }

    static void Solid(GameObject on, Mesh mesh)
    {
        var c = on.AddComponent<MeshCollider>();
        c.convex = true;
        c.sharedMesh = mesh;
    }

    // A convex outline in (z, y), counter-clockwise, stretched from x0 to x1. Faces point outward.
    static Mesh Prism(string name, float x0, float x1, params Vector2[] outline)
    {
        int n = outline.Length;
        var v = new Vector3[n * 2];
        for (int i = 0; i < n; i++)
        {
            v[i] = new Vector3(x0, outline[i].y, outline[i].x);
            v[n + i] = new Vector3(x1, outline[i].y, outline[i].x);
        }
        var t = new List<int>();
        for (int i = 1; i + 1 < n; i++)
        {
            t.AddRange(new[] { 0, i, i + 1 });
            t.AddRange(new[] { n, n + i + 1, n + i });
        }
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            t.AddRange(new[] { i, n + i, n + j, i, n + j, j });
        }
        var mesh = new Mesh { name = name, vertices = v, triangles = t.ToArray() };
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    static void BuildWalls(Transform root)
    {
        var walls = WorldKit.Group("Walls", root);
        var doors = WorldKit.Group("Doors", root);

        // Wall(walls, doors, x1, z1, x2, z2, floor height, wall height, doorways...)
        // Each DoorGap is (position along the wall, width); width defaults to 2 m.
        // south exterior, entrance
        WorldKit.Wall(walls, doors, 0f, 0f, 24f, 0f, 0f, H, new WorldKit.DoorGap(12f));
        // east exterior
        WorldKit.Wall(walls, doors, 24f, 0f, 24f, 20f, 0f, H);
        // north exterior
        WorldKit.Wall(walls, doors, 0f, 20f, 24f, 20f, 0f, H);
        // west exterior
        WorldKit.Wall(walls, doors, 0f, 0f, 0f, 20f, 0f, H);
        // hall | living room (door) and bedroom (door)
        WorldKit.Wall(walls, doors, 9f, 0f, 9f, 20f, 0f, H, new WorldKit.DoorGap(5f), new WorldKit.DoorGap(13f));
        // hall | kitchen (door) and powder room (door)
        WorldKit.Wall(walls, doors, 15f, 0f, 15f, 20f, 0f, H, new WorldKit.DoorGap(5f), new WorldKit.DoorGap(17f));
        // living room | bedroom
        WorldKit.Wall(walls, doors, 0f, 10f, 9f, 10f, 0f, H);
        // ensuite east wall (door)
        WorldKit.Wall(walls, doors, 4f, 15f, 4f, 20f, 0f, H, new WorldKit.DoorGap(17f));
        // ensuite south wall
        WorldKit.Wall(walls, doors, 0f, 15f, 4f, 15f, 0f, H);
        // powder room south wall
        WorldKit.Wall(walls, doors, 15f, 15f, 19f, 15f, 0f, H);
        // powder room east wall
        WorldKit.Wall(walls, doors, 19f, 15f, 19f, 20f, 0f, H);

        var wallMat = HouseMaterial("WallMaterial", "HouseWallCream");
        if (wallMat != null)
            foreach (var r in walls.GetComponentsInChildren<Renderer>())
                r.sharedMaterial = wallMat;

        BuildTrim(root, walls);
    }

    // A dark baseboard along the foot of every wall piece (not the lintels over doorways). It is a
    // solid box 2 cm proud of the wall on both faces, tagged Wall so it reads as part of the wall.
    static void BuildTrim(Transform root, Transform walls)
    {
        AddBaseboards(root, walls, 0f);
    }

    static void AddBaseboards(Transform parent, Transform walls, float floor)
    {
        var trim = WorldKit.Group("Trim", parent);
        var mat = WorldKit.Mat("Trim");
        const float height = 0.12f, proud = 0.02f;

        foreach (var r in walls.GetComponentsInChildren<Renderer>())
        {
            Bounds b = r.bounds;
            if (b.min.y > floor + 0.05f) continue; // lintel above a doorway

            bool alongX = b.size.x > b.size.z;
            Vector3 size = alongX
                ? new Vector3(b.size.x, height, b.size.z + 2f * proud)
                : new Vector3(b.size.x + 2f * proud, height, b.size.z);
            WorldKit.Box("Baseboard", "Wall", new Vector3(b.center.x, floor + height / 2f, b.center.z), size, trim, mat);
        }
    }

    static readonly Prop[] Props =
    {
        // living room (0..9, 0..10), door east z 4..6
        new Prop("Living Sofa", F, "loungeSofa", 4.5f, 7.4f, 3.2f, 0.85f, 1f, "Fabric", yaw: 180f),
        new Prop("Coffee Table", F, "tableCoffee", 4.5f, 4.8f, 1.8f, 0.45f, 0.9f, "Wood", yaw: 0f),
        new Prop("TV Stand", F, "cabinetTelevision", 4.5f, 0.5f, 2.4f, 0.5f, 0.5f, "Dark", yaw: 0f, back: true),
        new Prop("Television", F, "televisionModern", 4.5f, 0.45f, 1.6f, 0.9f, 0.1f, "Dark", y0: 0.62f, yaw: 0f, back: true),
        new Prop("Living Armchair", C, "loungeChair", 1.5f, 4.8f, 0.9f, 0.85f, 0.9f, "Fabric", yaw: 90f),
        new Prop("Bookshelf", F, "bookcaseOpen", 0.45f, 8.6f, 0.4f, 2f, 2f, "Wood", yaw: 90f, back: true, row: true),
        new Prop("Side Table", F, "cabinetBed", 8.6f, 8.8f, 0.5f, 0.6f, 0.5f, "Wood", yaw: 270f, back: true),
        new Prop("Floor Lamp", F, "lampRoundFloor", 0.6f, 1f, 0.35f, 1.6f, 0.35f, "Steel", yaw: 0f),

        // hall
        new Prop("Console Table", F, "sideTable", 9.5f, 2f, 0.5f, 0.9f, 1.4f, "Wood", yaw: 90f, back: true),
        new Prop("Coat Rack", F, "coatRackStanding", 14.55f, 1.5f, 0.4f, 1.8f, 0.4f, "Wood", yaw: 0f),

        // kitchen (15..24, 0..15) + dining (19..24, 15..20), door west z 4..6
        new Prop("Fridge", F, "kitchenFridgeLarge", 16f, 0.6f, 1f, 1.9f, 0.9f, "Steel", yaw: 0f, back: true),
        // One unbroken run along the south wall, fridge to corner; the east-wall run starts where it ends.
        new Prop("Counter West", F, "kitchenCabinetDrawer", 17.52f, 0.45f, 2f, 0.9f, 0.7f, "White", yaw: 0f, back: true, row: true),
        new Prop("Stove", F, "kitchenStoveElectric", 19.02f, 0.45f, 1f, 0.9f, 0.7f, "Dark", yaw: 0f, back: true, row: true),
        new Prop("Range Hood", F, "hoodLarge", 19.02f, 0.4f, 1f, 0.6f, 0.6f, "Steel", y0: 1.6f, yaw: 0f, back: true),
        new Prop("Kitchen Sink", F, "kitchenSink+kitchenCabinetDrawer", 20.51f, 0.45f, 2f, 0.9f, 0.7f, "Steel", yaw: 0f, back: true, row: true),
        new Prop("Counter East", F, "kitchenCabinet", 22.7f, 0.45f, 2.39f, 0.9f, 0.7f, "White", yaw: 0f, back: true, row: true),
        new Prop("Counter Wall", F, "kitchenCabinet", 23.55f, 2.91f, 0.7f, 0.9f, 3.78f, "White", yaw: 270f, back: true, row: true),
        new Prop("Kitchen Island", F, "kitchenCabinet", 19.5f, 4.5f, 3f, 0.95f, 1.2f, "Wood", yaw: 180f, row: true),
        new Prop("Bar Stool 1", C, "stoolBar", 18.6f, 5.3f, 0.4f, 0.7f, 0.4f, "Dark", yaw: 180f),
        new Prop("Bar Stool 2", C, "stoolBar", 19.5f, 5.3f, 0.4f, 0.7f, 0.4f, "Dark", yaw: 180f),
        new Prop("Bar Stool 3", C, "stoolBar", 20.4f, 5.3f, 0.4f, 0.7f, 0.4f, "Dark", yaw: 180f),
        new Prop("Dining Table", F, "table", 20f, 11.5f, 2.4f, 0.75f, 1.2f, "Wood", yaw: 0f),
        new Prop("Dining Chair 1", C, "chair", 19.5f, 10.65f, 0.5f, 0.9f, 0.5f, "Wood", yaw: 0f),
        new Prop("Dining Chair 2", C, "chair", 20.5f, 10.65f, 0.5f, 0.9f, 0.5f, "Wood", yaw: 0f),
        new Prop("Dining Chair 3", C, "chair", 19.5f, 12.35f, 0.5f, 0.9f, 0.5f, "Wood", yaw: 180f),
        new Prop("Dining Chair 4", C, "chair", 20.5f, 12.35f, 0.5f, 0.9f, 0.5f, "Wood", yaw: 180f),
        new Prop("Dining Chair 5", C, "chair", 18.75f, 11.5f, 0.5f, 0.9f, 0.5f, "Wood", yaw: 90f),
        new Prop("Dining Chair 6", C, "chair", 21.25f, 11.5f, 0.5f, 0.9f, 0.5f, "Wood", yaw: 270f),
        new Prop("China Cabinet", F, "bookcaseClosedDoors", 23.5f, 14f, 0.5f, 1.7f, 2f, "Wood", yaw: 270f, back: true, row: true),
        new Prop("Pantry Shelf", F, "bookcaseOpen", 23.55f, 18.2f, 0.5f, 2f, 2.6f, "Wood", yaw: 270f, back: true, row: true),

        // powder room (15..19, 15..20), door west z 16..18
        new Prop("Powder Toilet", F, "toilet", 17.5f, 19.5f, 0.45f, 0.45f, 0.75f, "White", yaw: 180f, back: true, scale: 0.4f),
        new Prop("Powder Vanity", F, "bathroomSink", 18.6f, 17f, 0.5f, 0.9f, 0.9f, "White", yaw: 270f, back: true, scale: 0.8f),

        // ground bedroom (0..9, 10..20), door east z 12..14
        new Prop("Bed", F, "bedDouble", 6.5f, 18.75f, 1.6f, 0.6f, 2.1f, "Linen", yaw: 180f, back: true),
        new Prop("Nightstand Left", F, "cabinetBedDrawer", 5.2f, 19.5f, 0.5f, 0.5f, 0.5f, "Wood", yaw: 180f, back: true),
        new Prop("Nightstand Right", F, "cabinetBedDrawer", 7.8f, 19.5f, 0.5f, 0.5f, 0.5f, "Wood", yaw: 180f, back: true),
        new Prop("Wardrobe", F, "bookcaseClosedDoors", 2f, 10.6f, 2f, 2f, 0.6f, "Wood", yaw: 0f, back: true, row: true),
        new Prop("Dresser", F, "cabinetTelevisionDoors", 0.5f, 12.5f, 0.5f, 0.9f, 1.6f, "Wood", yaw: 90f, back: true),
        new Prop("Desk", F, "desk", 5.5f, 10.6f, 1.4f, 0.75f, 0.7f, "Wood", yaw: 0f, back: true),
        new Prop("Bedroom Chair", C, "chairDesk", 5.5f, 11.5f, 0.5f, 0.9f, 0.5f, "Dark", yaw: 180f),

        // ensuite (0..4, 15..20), door east z 16..18
        new Prop("Ensuite Toilet", F, "toilet", 0.5f, 19.2f, 0.75f, 0.45f, 0.45f, "White", yaw: 90f, back: true, scale: 0.4f),
        new Prop("Ensuite Vanity", F, "bathroomSink", 2.5f, 19.55f, 1f, 0.9f, 0.5f, "White", yaw: 180f, back: true, scale: 0.8f),
        new Prop("Ensuite Shower", F, "showerRound", 0.62f, 15.62f, 1f, 2f, 1f, "Steel", yaw: 0f, scale: 0.85f), // curved front into the room

        // extra furniture (all tagged Furniture, so the chair count the LLM sees does not change)
        new Prop("Side Table 2", F, "cabinetBed", 2f, 9.5f, 0.5f, 0.6f, 0.5f, "Wood", yaw: 180f, back: true),
        new Prop("Living Armchair 2", F, "loungeChair", 6.8f, 2.8f, 0.9f, 0.85f, 0.9f, "Fabric", yaw: 180f),
        new Prop("Bedroom Lamp", F, "lampRoundFloor", 8.5f, 19.4f, 0.35f, 1.6f, 0.35f, "Steel", yaw: 0f),
        new Prop("Hall Stool 1", F, "stoolBar", 9.55f, 7.6f, 0.4f, 0.7f, 0.4f, "Dark", yaw: 90f, back: true),
        new Prop("Hall Stool 2", F, "stoolBar", 9.55f, 8.3f, 0.4f, 0.7f, 0.4f, "Dark", yaw: 90f, back: true),

        // study, upstairs (9..15, 7.4..20); the stairs come up at x 13..14.9, z 13.9
        new Prop("Study Desk", F, "desk", 11f, 19.5f, 1.4f, 0.75f, 0.7f, "Wood", y0: Upper, yaw: 180f, back: true),
        new Prop("Study Chair", C, "chairDesk", 11f, 18.5f, 0.5f, 0.9f, 0.5f, "Dark", y0: Upper, yaw: 0f),
        new Prop("Study Bookshelf", F, "bookcaseOpen", 9.45f, 15.5f, 0.4f, 2f, 2f, "Wood", y0: Upper, yaw: 90f, back: true, row: true),
        new Prop("Study Sofa", F, "loungeSofa", 9.6f, 11f, 1f, 0.85f, 2f, "Fabric", y0: Upper, yaw: 90f, back: true),
        new Prop("Study Lamp", F, "lampRoundFloor", 9.6f, 8.6f, 0.35f, 1.6f, 0.35f, "Steel", y0: Upper, yaw: 0f),
    };

    // ---- Nature Kit decor ----------------------------------------------------------------------
    // (model, height in metres), stacked bottom to top. surface = the name of a prop above, to
    // stand on its top (x, z are then taken from it); otherwise the item stands on the floor at x, z.
    struct Decor
    {
        public string name, surface;
        public float x, z, floor;
        public (string model, float height)[] layers;

        public Decor(string name, string surface, float x, float z, params (string model, float height)[] layers)
        {
            this.name = name; this.surface = surface; this.x = x; this.z = z; this.layers = layers; floor = 0f;
        }

        public Decor(string name, string surface, float x, float z, (string model, float height)[] layers, float floor)
            : this(name, surface, x, z, layers)
        {
            this.floor = floor;
        }
    }

    const string DecorFolder = "Props/Nature/";
    static readonly (string model, float height)[] BigPlant = { ("pot_large", 0.45f), ("plant_bushDetailed", 0.9f) };
    static readonly (string model, float height)[] TallPlant = { ("pot_large", 0.45f), ("plant_bush", 1.3f) };

    static readonly Decor[] DecorItems =
    {
        // hall
        new Decor("Hall Plant 1", null, 14.4f, 3f, TallPlant),   // both moved to make room for the stairs
        new Decor("Hall Plant 2", null, 14.4f, 14.7f, BigPlant),
        new Decor("Hall Plant 3", null, 9.6f, 10.6f, BigPlant),
        new Decor("Hall Plant 4", null, 12f, 19.3f, TallPlant),
        new Decor("Console Statue", "Console Table", 0f, 0f, ("statue_head", 0.35f)),

        // study, upstairs
        new Decor("Study Plant", null, 14.3f, 19.3f, TallPlant, Upper),

        // living room
        new Decor("Living Plant 1", null, 8.4f, 1f, BigPlant), // the tall one, pushed off the walls, stood in front of Living Armchair 2
        new Decor("Living Plant 2", null, 0.7f, 6.4f, BigPlant),
        new Decor("Living Cactus", "Side Table", 0f, 0f, ("pot_small", 0.12f), ("cactus_short", 0.3f)),

        // bedroom
        new Decor("Bedroom Plant 1", null, 0.7f, 14.3f, BigPlant),
        new Decor("Bedroom Plant 2", null, 8.4f, 11f, TallPlant),
        new Decor("Nightstand Plant", "Nightstand Left", 0f, 0f, ("pot_small", 0.12f), ("plant_bushSmall", 0.25f)),

        // kitchen and dining
        new Decor("Dining Plant 1", null, 19.7f, 15.8f, BigPlant),
        new Decor("Dining Plant 2", null, 21.5f, 19.3f, TallPlant),
        new Decor("Cabinet Statue", "China Cabinet", 0f, 0f, ("statue_column", 0.5f)),
    };

    // Places one stack of Nature Kit models and gives the stack one solid box.
    static void BuildDecor(Transform props)
    {
        var group = WorldKit.Group("Decor", props.parent);
        var skipped = new List<string>();

        foreach (var d in DecorItems)
        {
            float x = d.x, z = d.z, y = d.floor;
            if (d.surface != null)
            {
                var surface = props.Find(d.surface);
                if (surface == null) { skipped.Add(d.name + " (no prop called " + d.surface + ")"); continue; }
                Bounds sb = RenderBounds(surface.gameObject);
                x = sb.center.x; z = sb.center.z; y = sb.max.y;
            }

            var holder = new GameObject(d.name);
            holder.transform.SetParent(group, false);
            bool any = false;

            foreach (var layer in d.layers)
            {
                var prefab = Resources.Load<GameObject>(DecorFolder + layer.model);
                if (prefab == null) { skipped.Add(d.name + " (" + layer.model + ")"); continue; }

                var m = Spawn(prefab, holder.transform, 1f);
                float native = RenderBounds(m).size.y;
                if (native > 0.0001f) m.transform.localScale = Vector3.one * (layer.height / native);

                Bounds b = RenderBounds(m);
                m.transform.localPosition += new Vector3(x - b.center.x, y - b.min.y, z - b.center.z);
                y = RenderBounds(m).max.y;
                any = true;
            }

            if (!any) { Object.DestroyImmediate(holder); continue; }
            if (d.surface == null) OffTheWalls(holder, props.parent.Find(d.floor > 0f ? "Upstairs/Upper Walls" : "Walls"));

            Bounds all = RenderBounds(holder);
            var box = holder.AddComponent<BoxCollider>();
            box.center = all.center;
            box.size = all.size;
            TagAll(holder, F);
            WorldKit.Label(holder, LabelFor(d.name));
        }

        if (skipped.Count > 0)
            Debug.LogWarning("[ROVR House] Skipped decor (copy Assets/Resources/Props/Nature into the project): " + string.Join(", ", skipped.ToArray()));
    }

    // What the LLM calls each furnishing: everyday words, so "go to the sofa" works. Numbered sets take
    // their last word ("Dining Chair 3" is a chair, "Hall Plant 2" a plant); several props can share a
    // name, and the scan tells them apart by where they are.
    static readonly Dictionary<string, string> Labels = new Dictionary<string, string>
    {
        { "Living Sofa", "sofa" }, { "Coffee Table", "coffee table" }, { "TV Stand", "tv stand" }, { "Television", "tv" },
        { "Living Armchair", "armchair" }, { "Living Armchair 2", "armchair" }, { "Bookshelf", "bookshelf" },
        { "Side Table", "side table" }, { "Side Table 2", "side table" }, { "Floor Lamp", "lamp" }, { "Bedroom Lamp", "lamp" },
        { "Console Table", "console table" }, { "Coat Rack", "coat rack" },
        { "Fridge", "fridge" }, { "Counter West", "counter" }, { "Counter East", "counter" }, { "Counter Wall", "counter" },
        { "Stove", "stove" }, { "Range Hood", "range hood" }, { "Kitchen Sink", "sink" }, { "Kitchen Island", "kitchen island" },
        { "Dining Table", "dining table" }, { "China Cabinet", "cabinet" }, { "Pantry Shelf", "shelf" },
        { "Powder Toilet", "toilet" }, { "Powder Vanity", "sink" }, { "Ensuite Toilet", "toilet" }, { "Ensuite Vanity", "sink" },
        { "Ensuite Shower", "shower" }, { "Bed", "bed" }, { "Nightstand Left", "nightstand" }, { "Nightstand Right", "nightstand" },
        { "Wardrobe", "wardrobe" }, { "Dresser", "dresser" }, { "Desk", "desk" }, { "Bedroom Chair", "chair" },
        { "Study Desk", "desk" }, { "Study Bookshelf", "bookshelf" }, { "Study Sofa", "sofa" },
        { "Console Statue", "statue" }, { "Cabinet Statue", "statue" }, { "Living Cactus", "cactus" },
    };

    static string LabelFor(string name)
    {
        if (Labels.TryGetValue(name, out string label)) return label;
        string trimmed = name.TrimEnd(' ', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        return trimmed.Substring(trimmed.LastIndexOf(' ') + 1).ToLowerInvariant();
    }

    static void BuildProps(Transform root)
    {
        var group = WorldKit.Group("Props", root);
        float k = KitScale / KitUnit();
        var fallbacks = new List<string>();

        foreach (var p in Props)
        {
            GameObject obj = BuildKitProp(group, p, k);

            if (obj == null)
            {
                // Model not found: keep the old coloured blockout box so the world is still complete.
                Vector3 center = new Vector3(p.pos.x, p.y0 + p.size.y / 2f, p.pos.z);
                obj = WorldKit.Box(p.name, p.tag, center, p.size, group, WorldKit.Mat(p.mat));
                fallbacks.Add(p.name + " (" + p.model + ")");
            }

            obj.name = p.name;
            WorldKit.Label(obj, LabelFor(p.name));
        }

        BuildDecor(group);

        if (fallbacks.Count > 0)
            Debug.LogWarning("[ROVR House] " + fallbacks.Count + " prop(s) used blockout boxes because no model was found in "
                             + "Assets/Resources/Props: " + string.Join(", ", fallbacks.ToArray()));
    }

    // Unity units per native model unit, as imported. 1 when the FBX imported at its file scale.
    static float KitUnit()
    {
        var probe = Resources.Load<GameObject>("Props/kitchenCabinet");
        if (probe == null) return 1f;

        var inst = (GameObject)PrefabUtility.InstantiatePrefab(probe);
        float height = RenderBounds(inst).size.y;
        Object.DestroyImmediate(inst);

        return height > 0.0001f ? height / KitReferenceHeight : 1f;
    }

    // Builds one prop from kit models. Returns null if any of its models is missing.
    //
    // Everything is first laid out in an un-rotated "holder" whose local axes are the model's own
    // (front = NativeFrontYaw), measured from the real mesh bounds, and only then is the holder
    // moved and turned to face `yaw`. That keeps the maths simple and makes the collider exact.
    static GameObject BuildKitProp(Transform group, Prop p, float k)
    {
        string[] names = p.model.Split('+');
        var prefabs = new GameObject[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            prefabs[i] = Resources.Load<GameObject>("Props/" + names[i]);
            if (prefabs[i] == null) return null;
        }

        float turn = p.yaw - NativeFrontYaw;                               // holder rotation about Y
        bool swap = Mathf.Abs(Mathf.Sin(turn * Mathf.Deg2Rad)) > 0.5f;     // turned a quarter: local X is world Z
        float runLength = swap ? p.size.z : p.size.x;                      // target length along local X
        float depthTarget = swap ? p.size.x : p.size.z;                    // target depth along local Z
        float backSign = Mathf.Cos(NativeFrontYaw * Mathf.Deg2Rad) < 0f ? 1f : -1f; // which local Z side is the back
        float s = k * p.scale;

        var holder = new GameObject(p.name);
        holder.transform.SetParent(group, false);

        // How many modules make up the run, and how much each is stretched to fill it.
        int count = names.Length;
        float moduleWidth = 0f;
        float stretch = 1f;
        if (p.row)
        {
            var probe = Spawn(prefabs[0], holder.transform, s);
            moduleWidth = RenderBounds(probe).size.x;
            Object.DestroyImmediate(probe);

            count = Mathf.Max(names.Length, Mathf.RoundToInt(runLength / moduleWidth));
            stretch = Mathf.Clamp(runLength / count / moduleWidth, MinStretch, MaxStretch);
        }

        for (int i = 0; i < count; i++)
        {
            var m = Spawn(prefabs[i % prefabs.Length], holder.transform, s);
            if (ModelFrontFix.TryGetValue(names[i % names.Length], out float fix))
                m.transform.localRotation = Quaternion.Euler(0f, fix, 0f);
            if (p.row)
            {
                Vector3 ls = m.transform.localScale;
                m.transform.localScale = new Vector3(ls.x * stretch, ls.y, ls.z);
            }

            // Kit models have their pivot at a corner, so centre each one from its measured bounds:
            // centred along the run, sitting on the floor, and (for wall pieces) flush at the back.
            Bounds b = RenderBounds(m);
            float cx = p.row ? (i - (count - 1) * 0.5f) * moduleWidth * stretch : 0f;
            float cz = p.back ? backSign * (depthTarget - b.size.z) * 0.5f : 0f;
            m.transform.localPosition += new Vector3(cx - b.center.x, -b.min.y, cz - b.center.z);
        }

        // One solid box over the whole prop, measured before the holder is moved or turned.
        Bounds all = RenderBounds(holder);
        var box = holder.AddComponent<BoxCollider>();
        box.center = all.center;
        box.size = all.size;

        holder.transform.localPosition = new Vector3(p.pos.x, p.y0, p.pos.z);
        holder.transform.localRotation = Quaternion.Euler(0f, turn, 0f);

        TagAll(holder, p.tag);
        if (p.back) AgainstTheWall(holder, p.yaw);
        return holder;
    }

    // Moves a back:true prop so its back touches the wall behind it (the baseboard's face). The (x, z)
    // in the table only roughly says where that wall is, and the models aren't the size of their
    // footprints, so it is measured: a ray from the prop's middle, above the baseboard, straight back.
    static void AgainstTheWall(GameObject prop, float yaw)
    {
        var box = prop.GetComponent<BoxCollider>();
        if (box == null) return;
        Physics.SyncTransforms();
        Vector3 back = Quaternion.Euler(0f, yaw + 180f, 0f) * Vector3.forward;
        Bounds b = box.bounds;
        float halfDepth = Mathf.Abs(back.x) > 0.5f ? b.extents.x : b.extents.z;
        float floor = b.min.y >= Upper - 0.1f ? Upper : 0f;
        Vector3 from = new Vector3(b.center.x, floor + Mathf.Clamp(b.center.y - floor, 0.3f, 1.2f), b.center.z);

        var hits = Physics.RaycastAll(from, back, halfDepth + 1f, ~0, QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, (x, y) => x.distance.CompareTo(y.distance));
        foreach (var hit in hits)
        {
            if (hit.collider.transform.IsChildOf(prop.transform) || !hit.collider.CompareTag("Wall")) continue;
            float gap = hit.distance - halfDepth - AgainstWall;
            if (Mathf.Abs(gap) < 0.6f) prop.transform.position += back * gap;
            return;
        }
    }

    // A floor plant whose pot or leaves reach into a wall is moved out, away from the wall, so nothing
    // shows through into the next room.
    static void OffTheWalls(GameObject item, Transform walls)
    {
        for (int pass = 0; pass < 3; pass++)
        {
            Bounds b = RenderBounds(item);
            bool moved = false;
            foreach (var wall in walls.GetComponentsInChildren<Collider>())
            {
                Bounds w = wall.bounds;
                if (w.min.y > b.max.y || !w.Intersects(b)) continue; // lintels over doorways stand above the plants
                float right = w.max.x - b.min.x, left = b.max.x - w.min.x;
                float front = w.max.z - b.min.z, behind = b.max.z - w.min.z;
                float pushX = right < left ? right : -left;
                float pushZ = front < behind ? front : -behind;
                Vector3 push = Mathf.Abs(pushX) < Mathf.Abs(pushZ) ? new Vector3(pushX, 0f, 0f) : new Vector3(0f, 0f, pushZ);
                item.transform.position += push + push.normalized * 0.03f;
                moved = true;
                break;
            }
            if (!moved) return;
        }
    }

    // ---- Doors ----------------------------------------------------------------------------------
    // Which side of its wall each doorway's leaves fold back against, by the doorway's centre (x, z):
    // +1 toward +X / +Z, -1 toward -X / -Z. Each door opens into the room behind it; the entrance into the hall.
    static readonly (float x, float z, float side)[] DoorSwing =
    {
        (12f, 0f, 1f),   // entrance: into the hall
        (9f, 5f, -1f),   // living room
        (9f, 13f, -1f),  // bedroom
        (15f, 5f, 1f),   // kitchen
        (15f, 17f, 1f),  // powder room
        (4f, 17f, -1f),  // ensuite
    };

    const float FrameProud = 0.02f;    // the frame stands proud of both wall faces, like the baseboards
    const float LeafClearance = 0.03f; // between an open leaf and the wall face, clear of the baseboard
    const float LeafLift = 0.01f;      // under the leaves

    // A frame in every doorway, under its `Door` marker and tagged Door, so a doorway is still one
    // "door" to the LLM (and "go to the door" still aims at the middle of the gap). Its jambs and head
    // are solid, colliders on the marker; the opening between them stays clear. The two leaves lie
    // open against the wall, tagged Wall like the baseboards: part of the wall now, not a place to go.
    static void BuildDoors(Transform root)
    {
        var frameModel = Resources.Load<GameObject>("Props/doorwayOpen");
        var doorModel = Resources.Load<GameObject>("Props/doorway");
        var leafModel = doorModel != null ? doorModel.transform.Find("door") : null;
        if (frameModel == null || leafModel == null)
        {
            Debug.LogWarning("[ROVR House] No door models (Assets/Resources/Props/doorwayOpen and doorway): the doorways are left as open gaps.");
            return;
        }

        float k = KitScale / KitUnit();
        var doors = root.Find("Doors");
        var markers = new List<Transform>();
        foreach (Transform t in doors) markers.Add(t);
        foreach (var marker in markers)
            BuildDoor(marker, frameModel, leafModel.gameObject, k, doors, root);
    }

    static void BuildDoor(Transform marker, GameObject frameModel, GameObject leafModel, float k, Transform doors, Transform root)
    {
        var gap = marker.GetComponent<BoxCollider>();
        bool alongX = gap.size.x > gap.size.z;                // the wall runs along X
        float width = alongX ? gap.size.x : gap.size.z;
        float depth = WorldKit.WallThickness + 2f * FrameProud;
        Vector3 c = marker.position;                          // middle of the gap, DoorHeight / 2 up
        float floor = c.y - WorldKit.DoorHeight / 2f;
        float along = alongX ? c.x : c.z, across = alongX ? c.z : c.x;
        float side = SwingSide(c);
        Vector3 Point(float a, float y, float n) => alongX ? new Vector3(a, y, n) : new Vector3(n, y, a);

        // Native sizes, measured un-turned: x across the opening, y up, z through the wall.
        var frame = Spawn(frameModel, marker, 1f);
        Vector3 frameSize = RenderBounds(frame).size;
        var leafProbe = Object.Instantiate(leafModel, marker);
        leafProbe.transform.localPosition = Vector3.zero;
        leafProbe.transform.localRotation = Quaternion.identity;
        leafProbe.transform.localScale = Vector3.one;
        Bounds probe = RenderBounds(leafProbe);
        Vector3 leafSize = probe.size;
        // The leaf's pivot is its hinge: +1 if that's its +X edge (import can mirror the model).
        float hinge = leafProbe.transform.position.x > probe.center.x ? 1f : -1f;
        Object.DestroyImmediate(leafProbe);

        // The frame fills the gap; its jambs and head scale with it.
        frame.transform.localScale = new Vector3(width / frameSize.x, WorldKit.DoorHeight / frameSize.y, depth / frameSize.z);
        frame.transform.localRotation = Quaternion.Euler(0f, alongX ? 0f : 90f, 0f);
        Bounds fb = RenderBounds(frame);
        frame.transform.position += new Vector3(c.x - fb.center.x, floor - fb.min.y, c.z - fb.center.z);
        TagAll(frame, "Door");

        float jamb = width * (1f - leafSize.x / frameSize.x) / 2f;
        float head = WorldKit.DoorHeight * (1f - leafSize.y / frameSize.y);
        AddSolidBox(marker, Point(along - width / 2f + jamb / 2f, c.y, across), Point(jamb, WorldKit.DoorHeight, depth));
        AddSolidBox(marker, Point(along + width / 2f - jamb / 2f, c.y, across), Point(jamb, WorldKit.DoorHeight, depth));
        AddSolidBox(marker, Point(along, floor + WorldKit.DoorHeight - head / 2f, across), Point(width - 2f * jamb, head, depth));

        // Two leaves, each hinged at a jamb and swung right round, flat against the wall beside the gap.
        float leafWidth = (width - 2f * jamb) / 2f;
        float leafHeight = WorldKit.DoorHeight - head - LeafLift;
        var props = root.Find("Props");
        var decor = root.Find("Decor");
        foreach (float end in new[] { -1f, 1f })
        {
            var leaf = Object.Instantiate(leafModel, doors);
            leaf.name = "Door Leaf";
            leaf.transform.localPosition = Vector3.zero;
            leaf.transform.localScale = new Vector3(leafWidth / leafSize.x, leafHeight / leafSize.y, k);
            // Turn the hinge edge toward the gap, so the handle ends up at the free edge.
            bool hingeTowardPlus = hinge * -end > 0f;
            float yaw = alongX ? (hingeTowardPlus ? 0f : 180f) : (hingeTowardPlus ? -90f : 90f);
            leaf.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);

            Bounds lb = RenderBounds(leaf);
            float thickness = alongX ? lb.size.z : lb.size.x;
            Vector3 target = Point(along + end * (width / 2f - jamb + leafWidth / 2f), floor + LeafLift + lb.size.y / 2f,
                                   across + side * (WorldKit.WallThickness / 2f + LeafClearance + thickness / 2f));
            leaf.transform.position += target - lb.center;
            leaf.AddComponent<BoxCollider>();
            TagAll(leaf, "Wall");

            // An open leaf needs bare wall: say so if furniture or a plant is in the way.
            Physics.SyncTransforms();
            Bounds b = leaf.GetComponent<Collider>().bounds;
            foreach (var hit in Physics.OverlapBox(b.center, b.extents * 0.98f, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore))
                if ((props != null && hit.transform.IsChildOf(props)) || (decor != null && hit.transform.IsChildOf(decor)))
                    Debug.LogWarning("[ROVR House] An open door leaf at " + b.center.ToString("F1") + " runs into '" + hit.name + "'");
        }
    }

    static float SwingSide(Vector3 doorway)
    {
        foreach (var d in DoorSwing)
            if (Mathf.Abs(d.x - doorway.x) < 0.1f && Mathf.Abs(d.z - doorway.z) < 0.1f) return d.side;
        Debug.LogWarning("[ROVR House] No DoorSwing entry for the doorway at " + doorway.ToString("F1") + ": its leaves fold toward +X / +Z.");
        return 1f;
    }

    static void AddSolidBox(Transform on, Vector3 worldCenter, Vector3 size)
    {
        var box = on.gameObject.AddComponent<BoxCollider>();
        box.center = on.InverseTransformPoint(worldCenter);
        box.size = size;
    }

    static GameObject Spawn(GameObject prefab, Transform parent, float scale)
    {
        var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
        go.transform.localPosition = Vector3.zero;
        go.transform.localRotation = Quaternion.identity;
        go.transform.localScale = Vector3.one * scale;
        return go;
    }

    static Bounds RenderBounds(GameObject go)
    {
        var renderers = go.GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0) return new Bounds(go.transform.position, Vector3.zero);

        Bounds b = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++) b.Encapsulate(renderers[i].bounds);
        return b;
    }

    // The scene's grounding reads the tag of whatever collider a ray hits, so tag the root AND
    // every child. Then it doesn't matter which one is hit.
    static void TagAll(GameObject root, string tag)
    {
        if (string.IsNullOrEmpty(tag)) return;
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
            t.gameObject.tag = tag;
    }

    static void BuildLights(Transform root)
    {
        var lights = WorldKit.Group("Lights", root);

        WorldKit.AddLight(lights, "Living Room", new Vector3(4.5f, 2.6f, 5f), 9f);
        WorldKit.AddLight(lights, "Bedroom", new Vector3(4.5f, 2.6f, 15f), 9f);
        WorldKit.AddLight(lights, "Ensuite", new Vector3(2f, 2.6f, 17.5f), 5f);
        WorldKit.AddLight(lights, "Hall", new Vector3(12f, 2.6f, 10f), 9f);
        WorldKit.AddLight(lights, "Study", new Vector3(11.5f, Upper + 2.6f, 16.5f), 8f);
        WorldKit.AddLight(lights, "Stairwell", new Vector3(12.5f, Upper + 2.6f, 10.5f), 8f);
        WorldKit.AddLight(lights, "Kitchen", new Vector3(19.5f, 2.6f, 7.5f), 10f);
        WorldKit.AddLight(lights, "Dining", new Vector3(21.5f, 2.6f, 17.5f), 6f);
        WorldKit.AddLight(lights, "Powder Room", new Vector3(17f, 2.6f, 17.5f), 5f);
        WorldKit.AddLight(lights, "Hall South", new Vector3(12f, 2.6f, 4f), 7f);
        WorldKit.AddLight(lights, "Hall North", new Vector3(12f, 2.6f, 16f), 7f);
        WorldKit.AddLight(lights, "Kitchen Centre", new Vector3(19.5f, 2.6f, 8f), 7f);
        WorldKit.AddLight(lights, "Dining Table", new Vector3(19.5f, 2.6f, 11.5f), 6f);
    }
}
