// Assets/ROVR/HouseRooms.cs
// The House's rooms and doorways, in the House root's own coordinates (metres; the root is its south-west
// corner). They match the walls in Assets/Editor/HouseGenerator.cs: change both together.
//
//   living room (0..9, 0..10)      hall (9..15, 0..20)      kitchen and dining (15..24, 0..20)
//   bedroom (0..9, 10..20)                                  guest bathroom (15..19, 15..20)
//   bedroom bathroom (0..4, 15..20)
//
// Used by the house minimap (room names, the room the user is in) and by "get me out of this room"
// (TryWayOut), and by "go upstairs" / "go downstairs" (TryStairs). The study (9..15, 7.4..20) is the only
// room on the second floor, at the top of the stairs along the hall's east wall.
using UnityEngine;

namespace ROVR
{
    public static class HouseRooms
    {
        public struct Room
        {
            public string name;
            public Rect area;     // x, z in the House's coordinates
            public int priority;  // a smaller room inside a bigger one wins (the bathrooms)
            public int level;     // 0 ground floor, 1 upstairs
        }

        public struct Doorway
        {
            public Vector2 at;      // the middle of the gap, x, z
            public Vector2 across;  // unit, pointing from `a` to `b`
            public string a, b;     // the rooms either side ("outside" for the front door)
        }

        public static readonly Room[] Rooms =
        {
            new Room { name = "living room", area = Rect.MinMaxRect(0f, 0f, 9f, 10f) },
            new Room { name = "bedroom", area = Rect.MinMaxRect(0f, 10f, 9f, 20f) },
            new Room { name = "bedroom bathroom", area = Rect.MinMaxRect(0f, 15f, 4f, 20f), priority = 1 },
            new Room { name = "hall", area = Rect.MinMaxRect(9f, 0f, 15f, 20f) },
            new Room { name = "kitchen", area = Rect.MinMaxRect(15f, 0f, 24f, 20f) },
            new Room { name = "guest bathroom", area = Rect.MinMaxRect(15f, 15f, 19f, 20f), priority = 1 },
            new Room { name = "study", area = Rect.MinMaxRect(9f, 7.4f, 15f, 20f), level = 1 },
        };

        public static readonly Doorway[] Doorways =
        {
            new Doorway { at = new Vector2(12f, 0f), across = new Vector2(0f, -1f), a = "hall", b = "outside" },
            new Doorway { at = new Vector2(9f, 5f), across = new Vector2(1f, 0f), a = "living room", b = "hall" },
            new Doorway { at = new Vector2(9f, 13f), across = new Vector2(1f, 0f), a = "bedroom", b = "hall" },
            new Doorway { at = new Vector2(15f, 5f), across = new Vector2(1f, 0f), a = "hall", b = "kitchen" },
            new Doorway { at = new Vector2(15f, 17f), across = new Vector2(1f, 0f), a = "hall", b = "guest bathroom" },
            new Doorway { at = new Vector2(4f, 17f), across = new Vector2(-1f, 0f), a = "bedroom", b = "bedroom bathroom" },
        };

        public const float Width = 24f, Depth = 20f;
        public const float UpperFloor = 3.2f;       // the study's floor, above the ground floor
        const float UpstairsFrom = 2.9f;            // a point this high (eyes or feet) is on the second floor
        static readonly Vector2 StairFoot = new Vector2(13.95f, 6.6f), StairHead = new Vector2(13.95f, 15f);
        const float Beyond = 1.6f; // m past the doorway where "out" ends: the whole body through it
        const float ThroughBeyond = 1.2f; // m past the doorway where "go through the door" ends
        const float DoorReach = 2.5f;     // a door further than this from a doorway's middle isn't that doorway's

        static Transform _root;

        public static Transform Root
        {
            get
            {
                if (_root == null) { var go = GameObject.Find("House"); _root = go != null ? go.transform : null; }
                return _root;
            }
        }

        // 0 on the ground floor (and outside the House), 1 upstairs.
        public static int LevelAt(Vector3 world)
        {
            var root = Root;
            if (root == null) return 0;
            Vector3 p = root.InverseTransformPoint(world);
            return IsOver(p) && p.y > UpstairsFrom ? 1 : 0;
        }

        static bool IsOver(Vector3 local) => local.x > -2f && local.x < Width + 2f && local.z > -2f && local.z < Depth + 2f;

        // The ground floor's height when this position is in the House, whichever floor it's on.
        public static bool TryGround(Vector3 world, out float y)
        {
            var root = Root;
            y = root != null ? root.position.y : 0f;
            return root != null && IsOver(root.InverseTransformPoint(world));
        }

        // Raised things that are for walking on: the stairs' ramp and the second floor. The ceiling right
        // under that floor counts too: the route mesh merges the two, and "not walkable" would win.
        public static bool IsWalkway(Collider c)
        {
            return Root != null && (c.name == "Stairs" || c.name == "Upper Floor" || c.name == "Ceiling") && c.transform.IsChildOf(Root);
        }

        // One end of the stairs: just past the top (up) or the foot, and a point further on to face.
        // False outside the House.
        public static bool TryStairs(Vector3 body, bool up, out Vector3 point, out Vector3 face)
        {
            point = face = body;
            if (!TryGround(body, out _)) return false;
            Vector2 to = up ? StairHead : StairFoot;
            float y = up ? UpperFloor : 0f;
            point = Root.TransformPoint(new Vector3(to.x, y, to.y));
            face = Root.TransformPoint(new Vector3(to.x, y + 1.6f, to.y + (up ? 3f : -3f)));
            return true;
        }

        // The room at this world position, or null (outside the house, or no house).
        public static string RoomAt(Vector3 world)
        {
            var root = Root;
            if (root == null) return null;
            Vector3 p = root.InverseTransformPoint(world);
            string best = null;
            int bestPriority = -1;
            int level = LevelAt(world);
            foreach (var r in Rooms)
                if (r.level == level && r.area.Contains(new Vector2(p.x, p.z)) && r.priority > bestPriority) { best = r.name; bestPriority = r.priority; }
            return best;
        }

        // "Go through the door": the doorway that door stands in (the nearest doorway's middle within
        // DoorReach of it), and a spot just past it on the far side from the body, with a point further on to
        // face. False when the door isn't at one of the House's doorways.
        public static bool TryThrough(Vector3 body, Vector3 door, out Vector3 point, out Vector3 face)
        {
            point = face = body;
            var root = Root;
            if (root == null) return false;
            Vector3 d3 = root.InverseTransformPoint(door), b3 = root.InverseTransformPoint(body);
            Vector2 doorAt = new Vector2(d3.x, d3.z), bodyAt = new Vector2(b3.x, b3.z);
            float best = DoorReach;
            bool found = false;
            foreach (var d in Doorways)
            {
                float far = Vector2.Distance(doorAt, d.at);
                if (far > best) continue;
                best = far;
                // The far side: the way across the doorway that leads away from where the body is.
                Vector2 onward = Vector2.Dot(bodyAt - d.at, d.across) <= 0f ? d.across : -d.across;
                Vector2 p = d.at + onward * ThroughBeyond, f = d.at + onward * (ThroughBeyond + 3f);
                point = root.TransformPoint(new Vector3(p.x, b3.y, p.y));
                face = root.TransformPoint(new Vector3(f.x, b3.y + 1.6f, f.y));
                found = true;
            }
            return found;
        }

        // The way out of the room the body is in: a spot just through the nearest doorway that leads to a
        // bigger space (the hall, or outside from the hall; from a bathroom, the room it opens into), and a
        // point further on to face. False outside the house.
        public static bool TryWayOut(Vector3 body, out Vector3 point, out Vector3 face, out string room, out string into)
        {
            point = face = body;
            room = RoomAt(body);
            into = null;
            var root = Root;
            if (room == null || root == null) return false;

            if (LevelAt(body) > 0) // the study's only way out is down the stairs
            {
                into = "hall";
                return TryStairs(body, false, out point, out face);
            }

            float best = float.MaxValue;
            bool found = false;
            Vector3 local = root.InverseTransformPoint(body);
            foreach (var d in Doorways)
            {
                string other = d.a == room ? d.b : d.b == room ? d.a : null;
                if (other == null) continue;
                // From the hall, out means outside; from a room, it means toward the hall, not into its bathroom.
                bool smaller = other.Contains("bathroom") && !room.Contains("bathroom");
                float cost = Vector2.Distance(new Vector2(local.x, local.z), d.at) + (smaller ? 100f : 0f);
                if (cost >= best) continue;
                best = cost;
                Vector2 outward = d.a == room ? d.across : -d.across;
                Vector2 p = d.at + outward * Beyond, f = d.at + outward * (Beyond + 3f);
                point = root.TransformPoint(new Vector3(p.x, local.y, p.y));
                face = root.TransformPoint(new Vector3(f.x, local.y + 1.6f, f.y));
                into = other;
                found = true;
            }
            return found;
        }
    }
}
