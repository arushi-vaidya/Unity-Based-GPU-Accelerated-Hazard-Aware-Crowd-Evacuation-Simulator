// Procedural office building for the evacuation simulation ("Northgate Research Centre", level 1).
// 48 x 30 m footprint, 3.0 m ceilings, 14 rooms, corridors of 3.5 / 2.0 / 2.0 / 1.4 m, six emergency exits.
// Geometry is combined per material per zone (EvacMeshBuilder) into static meshes under Building/Visual
// (marked EvacNonBlocking). What blocks people is explicit: BoxColliders under Building/Collision (walls,
// desks, counters, shelves...) - exactly what EvacSceneExporter rasterises into the simulator's floor plan.
// Chairs, decor, floors, ceilings and signage are visual only.
//
//  z=30 +---------------------+-------------+-------------+    N
//       |                     | Library 206 | Quiet 207   |    ^
//       |  Open-Plan Office   +---- north corridor (2 m) -+ F  |
//       |  201          (D)   | Kitchen |pass| 203|204|205|
//  16.75+---------------------+---------+----+---+---+---+
//    B  |              main corridor (3.5 m)              |  C
//  13.25+------+--+----+-------------+---------+---------+
//       | Lab  |W |Srv |   Lobby     | Conf.   | Stair   |
//       | 101  |  |102 |  (A)        | 104     | core B  |
//    z=0+------+E-+----+-------------+---------+---------+  x=48
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Evac.EditorTools
{
    public static class EvacBuildingGenerator
    {
        public const float W = 48f, D = 30f, H = 3.0f, ExtT = 0.3f, IntT = 0.15f, DoorH = 2.2f;
        public const float CorrS = 13.25f, CorrN = 16.75f, NCorrS = 23.5f, NCorrN = 25.5f;

        public class ExitDef { public string id, name; public Vector3 outside; public Vector3 inward; public bool alongX; }
        public class RoomDef { public string name, number; public Rect r; public Material floor; public int spawn; }

        public class Result
        {
            public Transform root, exitsRoot, lightsRoot;
            public List<ExitDef> exits = new List<ExitDef>();
            public List<RoomDef> rooms = new List<RoomDef>();
            public List<Light> roomLights = new List<Light>();
            public List<Transform> beacons = new List<Transform>();
            public List<Renderer> beaconLenses = new List<Renderer>();
            public Rect footprint = new Rect(0, 0, W, D);
        }

        enum K { Door, Passage, Window, Exit, Storefront }
        struct Op { public float c, w; public K k; public Op(float c, float w, K k) { this.c = c; this.w = w; this.k = k; } }

        class Ctx
        {
            public EvacAssetFactory.Set M;
            public EvacMeshBuilder structure = new EvacMeshBuilder(), ceiling = new EvacMeshBuilder(), glass = new EvacMeshBuilder(), emissive = new EvacMeshBuilder(), exterior = new EvacMeshBuilder();
            public Transform root, visual, collision, floorCol, signage, roomsRoot, decor;
            public int ceilingLayer;
            public Result res;
            public System.Random rng = new System.Random(1234);
            public float R(float a, float b) => a + (float)rng.NextDouble() * (b - a);
        }

        static Transform Child(Transform p, string n) { var g = new GameObject(n); g.transform.SetParent(p, false); return g.transform; }
        static Vector3 L(Vector3 o, float yaw, float x, float y, float z) => o + Quaternion.Euler(0, yaw, 0) * new Vector3(x, y, z);

        static void Col(Ctx c, string name, Vector3 center, Vector3 size, float yaw = 0, Transform parent = null)
        {
            var g = new GameObject(name); g.transform.SetParent(parent ? parent : c.collision, false);
            g.transform.position = center; g.transform.rotation = Quaternion.Euler(0, yaw, 0);
            g.AddComponent<BoxCollider>().size = size;
            GameObjectUtility.SetStaticEditorFlags(g, StaticEditorFlags.NavigationStatic | StaticEditorFlags.BatchingStatic);
        }

        // ================================================================== entry point
        public static Result Build(Transform parent, EvacAssetFactory.Set mats, int ceilingLayer, bool furnish = true)
        {
            var c = new Ctx { M = mats, ceilingLayer = ceilingLayer, res = new Result() };
            c.root = Child(parent, "Building"); c.res.root = c.root;
            c.visual = Child(c.root, "Visual"); c.visual.gameObject.AddComponent<EvacNonBlocking>();
            c.collision = Child(c.root, "Collision");
            c.floorCol = Child(c.root, "Floor Colliders"); c.floorCol.gameObject.AddComponent<EvacNonBlocking>();
            c.signage = Child(c.root, "Signage"); c.signage.gameObject.AddComponent<EvacNonBlocking>();
            c.roomsRoot = Child(c.root, "Rooms");
            c.decor = Child(c.root, "Doors"); c.decor.gameObject.AddComponent<EvacNonBlocking>();
            c.res.lightsRoot = Child(c.root, "Interior Lights"); c.res.lightsRoot.gameObject.AddComponent<EvacNonBlocking>();

            DefineRooms(c);
            BuildWalls(c);
            BuildFloorsAndCeilings(c);
            if (furnish) Furnish(c);
            BuildSignage(c);
            BuildLights(c);
            DefineExits(c);

            c.structure.Commit(c.visual, "Structure");
            c.glass.Commit(c.visual, "Glazing", false);
            c.emissive.Commit(c.visual, "Light Fittings", false);
            c.ceiling.Commit(c.visual, "Ceilings & Roof", true, ceilingLayer);
            return c.res;
        }

        // ================================================================== rooms
        static void DefineRooms(Ctx c)
        {
            var M = c.M;
            void Room(string n, string num, float x0, float z0, float x1, float z1, Material f, int spawn) => c.res.rooms.Add(new RoomDef { name = n, number = num, r = Rect.MinMaxRect(x0, z0, x1, z1), floor = f, spawn = spawn });
            Room("Training Lab", "101", 0, 0, 12, CorrS, M.vinyl, 60);
            Room("Service Corridor", "", 12, 0, 14, CorrS, M.terrazzo, 0);
            Room("Server & Storage", "102", 14, 0, 18, CorrS, M.concrete, 10);
            Room("Reception Lobby", "103", 18, 0, 32, CorrS, M.stone, 70);
            Room("Conference Hall", "104", 32, 0, 40, CorrS, M.wood, 40);
            Room("Stair Core B", "S2", 40, 0, 48, CorrS, M.concrete, 0);
            Room("Main Corridor", "", 0, CorrS, W, CorrN, M.terrazzo, 0);
            Room("Open-Plan Office", "201", 0, CorrN, 20, D, M.carpetBlue, 120);
            Room("Kitchen & Break Room", "202", 20, CorrN, 28, NCorrS, M.vinyl, 30);
            Room("Service Passage", "", 28, CorrN, 29.4f, NCorrS, M.terrazzo, 0);
            Room("Office 203", "203", 29.4f, CorrN, 35.6f, NCorrS, M.carpetGrey, 8);
            Room("Office 204", "204", 35.6f, CorrN, 41.8f, NCorrS, M.carpetGrey, 8);
            Room("Office 205", "205", 41.8f, CorrN, W, NCorrS, M.carpetGrey, 8);
            Room("North Corridor", "", 20, NCorrS, W, NCorrN, M.terrazzo, 0);
            Room("Library", "206", 20, NCorrN, 34, D, M.wood, 40);
            Room("Quiet Room", "207", 34, NCorrN, W, D, M.carpetGrey, 25);
            foreach (var r in c.res.rooms)
            {
                var g = new GameObject("Room_" + (r.number != "" ? r.number + "_" : "") + r.name.Replace(' ', '_').Replace("&", "and"));
                g.transform.SetParent(c.roomsRoot, false); g.transform.position = new Vector3(r.r.center.x, 0, r.r.center.y);
                var rl = g.AddComponent<RoomLabel>(); rl.roomName = r.name; rl.roomNumber = r.number; rl.bounds = r.r;
            }
        }

        // ================================================================== walls
        static void WallX(Ctx c, float z, float x0, float x1, float t, bool ext, params Op[] ops) => Wall(c, true, z, x0, x1, t, ext, ops);
        static void WallZ(Ctx c, float x, float z0, float z1, float t, bool ext, params Op[] ops) => Wall(c, false, x, z0, z1, t, ext, ops);

        static void Wall(Ctx c, bool alongX, float fixedC, float a0, float a1, float t, bool ext, Op[] ops)
        {
            var M = c.M; var b = c.structure;
            float top = ext ? H + 0.75f : H;
            System.Array.Sort(ops, (p, q) => p.c.CompareTo(q.c));
            Vector3 P(float a, float y) => alongX ? new Vector3(a, y, fixedC) : new Vector3(fixedC, y, a);
            Vector3 S(float len, float h, float th) => alongX ? new Vector3(len, h, th) : new Vector3(th, h, len);
            string tag = (ext ? "ExtWall_" : "Wall_") + (alongX ? "z" : "x") + fixedC.ToString("0.##");
            void Seg(float s0, float s1, float y0, float y1, bool collide = true, bool baseboard = false)
            {
                if (s1 - s0 < 0.01f || y1 - y0 < 0.01f) return;
                var ctr = P((s0 + s1) / 2, (y0 + y1) / 2);
                b.Box(ext ? M.paintWarm : M.paintWhite, ctr, S(s1 - s0, y1 - y0, t));
                if (ext) // exterior face: render as concrete cladding (thin skin on the outer side)
                {
                    float outSign = OutsideSign(alongX, fixedC);
                    var skin = ctr + (alongX ? new Vector3(0, 0, outSign) : new Vector3(outSign, 0, 0)) * (t / 2 + 0.01f);
                    b.Box(M.concrete, skin, S(s1 - s0 + 0.02f, y1 - y0, 0.02f));
                }
                if (baseboard) b.Box(M.baseboard, P((s0 + s1) / 2, 0.05f), S(s1 - s0, 0.1f, t + 0.03f));
                if (collide) Col(c, tag, ctr, S(s1 - s0, y1 - y0, t));
            }
            float cur = a0;
            foreach (var o in ops)
            {
                float s0 = o.c - o.w / 2, s1 = o.c + o.w / 2;
                Seg(cur, s0, 0, top, true, true);
                switch (o.k)
                {
                    case K.Door: case K.Exit:
                        Seg(s0, s1, DoorH, top, true);
                        if (o.k == K.Door) DoorFrame(c, alongX, fixedC, o.c, o.w, t);
                        break;
                    case K.Passage:
                        Seg(s0, s1, 2.6f, top, true);
                        break;
                    case K.Window: case K.Storefront:
                        {
                            float sill = o.k == K.Window ? 0.9f : 0.08f, head = o.k == K.Window ? 2.4f : 2.75f;
                            Seg(s0, s1, 0, sill, true, true); Seg(s0, s1, head, top, true);
                            b.Box(M.metalDark, P(o.c, sill + 0.02f), S(o.w, 0.04f, t + (o.k == K.Window ? 0.12f : 0.02f)));
                            b.Box(M.metalDark, P(o.c, head - 0.03f), S(o.w, 0.06f, t * 0.6f));
                            int n = Mathf.Max(1, Mathf.RoundToInt(o.w / 1.25f));
                            for (int i = 0; i <= n; i++) b.Box(M.metalDark, P(s0 + o.w * i / n, (sill + head) / 2), S(0.05f, head - sill, t * 0.6f));
                            if (o.k == K.Storefront) b.Box(M.metalDark, P(o.c, 2.2f), S(o.w, 0.05f, t * 0.6f));
                            c.glass.Box(M.glass, P(o.c, (sill + head) / 2), S(o.w, head - sill, 0.02f));
                            Col(c, tag + "_glass", P(o.c, (sill + head) / 2), S(o.w, head - sill, 0.05f));
                        }
                        break;
                }
                cur = s1;
            }
            Seg(cur, a1, 0, top, true, true);
        }

        static float OutsideSign(bool alongX, float fixedC) => alongX ? (fixedC < D / 2 ? -1 : 1) : (fixedC < W / 2 ? -1 : 1);

        static void DoorFrame(Ctx c, bool alongX, float fixedC, float centre, float w, float t)
        {
            var M = c.M; var b = c.structure;
            Vector3 P(float a, float y) => alongX ? new Vector3(a, y, fixedC) : new Vector3(fixedC, y, a);
            Vector3 S(float len, float h, float th) => alongX ? new Vector3(len, h, th) : new Vector3(th, h, len);
            b.Box(M.metal, P(centre - w / 2 - 0.03f, DoorH / 2), S(0.06f, DoorH, t + 0.04f));
            b.Box(M.metal, P(centre + w / 2 + 0.03f, DoorH / 2), S(0.06f, DoorH, t + 0.04f));
            b.Box(M.metal, P(centre, DoorH + 0.03f), S(w + 0.12f, 0.06f, t + 0.04f));
            // interior door leaf, held open against the wall (visual only)
            var leaf = new EvacMeshBuilder();
            float hinge = centre - w / 2 + 0.02f; float leafW = w - 0.04f;
            float side = 1f; // swing into the +side
            Vector3 hp = P(hinge, 0); Vector3 along = alongX ? Vector3.right : Vector3.forward; Vector3 normal = alongX ? Vector3.forward : Vector3.right;
            Vector3 dir = Vector3.Slerp(along, normal * side, 0.92f).normalized;
            float yaw = Quaternion.LookRotation(dir).eulerAngles.y - 90f;
            var ctr = hp + dir * (leafW / 2) + normal * side * (t / 2) + Vector3.up * (DoorH - 0.02f) / 2;
            leaf.Box(M.doorWood, ctr, new Vector3(leafW, DoorH - 0.02f, 0.04f), yaw);
            leaf.Box(M.metal, ctr + dir * (leafW / 2 - 0.08f) + Vector3.down * 0.1f + Vector3.Cross(Vector3.up, dir) * 0.04f, new Vector3(0.12f, 0.02f, 0.04f), yaw);
            leaf.Commit(c.decor, "DoorLeaf", true);
        }

        static void BuildWalls(Ctx c)
        {
            float e = ExtT / 2;
            // ---- exterior
            WallX(c, 0, -e, W + e, ExtT, true,
                new Op(2.5f, 1.8f, K.Window), new Op(6f, 1.8f, K.Window), new Op(9.5f, 1.8f, K.Window),
                new Op(13f, 1.8f, K.Exit),
                new Op(16f, 1.6f, K.Window),
                new Op(20.5f, 4.6f, K.Storefront), new Op(25f, 1.8f, K.Exit), new Op(29.5f, 4.6f, K.Storefront),
                new Op(34.3f, 2.2f, K.Window), new Op(37.7f, 2.2f, K.Window),
                new Op(44f, 2.4f, K.Window));
            WallX(c, D, -e, W + e, ExtT, true,
                new Op(3f, 2.2f, K.Window), new Op(8f, 1.8f, K.Exit), new Op(12.5f, 2.2f, K.Window), new Op(16.5f, 2.2f, K.Window),
                new Op(23f, 2.4f, K.Window), new Op(28f, 2.4f, K.Window), new Op(31.5f, 1.6f, K.Window),
                new Op(38f, 2.4f, K.Window), new Op(43.5f, 2.4f, K.Window));
            WallZ(c, 0, e, D - e, ExtT, true,
                new Op(3.5f, 2f, K.Window), new Op(8.5f, 2f, K.Window), new Op(15f, 1.8f, K.Exit),
                new Op(20f, 2.2f, K.Window), new Op(24f, 2.2f, K.Window), new Op(28f, 2.2f, K.Window));
            WallZ(c, W, e, D - e, ExtT, true,
                new Op(3f, 2f, K.Window), new Op(9.5f, 2f, K.Window), new Op(15f, 1.8f, K.Exit),
                new Op(20f, 2.4f, K.Window), new Op(24.5f, 1.8f, K.Exit), new Op(27.8f, 2.4f, K.Window));

            // ---- main corridor
            WallX(c, CorrS, e, W - e, IntT, false,
                new Op(6f, 1.2f, K.Door), new Op(13f, 1.85f, K.Passage), new Op(16f, 1.0f, K.Door),
                new Op(21f, 3.6f, K.Passage), new Op(25f, 3.6f, K.Passage), new Op(29f, 3.6f, K.Passage),
                new Op(36f, 1.6f, K.Door), new Op(44f, 1.3f, K.Door));
            WallX(c, CorrN, e, W - e, IntT, false,
                new Op(5f, 1.6f, K.Door), new Op(15f, 1.6f, K.Door), new Op(24f, 1.4f, K.Door), new Op(28.7f, 1.4f, K.Passage),
                new Op(32.5f, 1.0f, K.Door), new Op(38.7f, 1.0f, K.Door), new Op(44.9f, 1.0f, K.Door));
            // ---- south rooms
            WallZ(c, 12, e, CorrS, IntT, false, new Op(3f, 1.0f, K.Door));
            WallZ(c, 14, e, CorrS, IntT, false, new Op(8f, 1.0f, K.Door));
            WallZ(c, 18, e, CorrS, IntT, false);
            WallZ(c, 32, e, CorrS, IntT, false, new Op(5f, 1.2f, K.Door));
            WallZ(c, 40, e, CorrS, IntT, false);
            // ---- north rooms
            WallZ(c, 20, CorrN, D - e, IntT, false, new Op(19.5f, 1.2f, K.Door), new Op(24.5f, 1.95f, K.Passage));
            WallX(c, NCorrS, 20, 28, IntT, false, new Op(24f, 1.2f, K.Door));
            WallZ(c, 28, CorrN, NCorrS, IntT, false);
            WallZ(c, 29.4f, CorrN, NCorrS, IntT, false);
            WallX(c, NCorrS, 29.4f, W - e, IntT, false, new Op(32.5f, 0.9f, K.Window), new Op(38.7f, 0.9f, K.Window), new Op(44.9f, 0.9f, K.Window));
            WallZ(c, 35.6f, CorrN, NCorrS, IntT, false);
            WallZ(c, 41.8f, CorrN, NCorrS, IntT, false);
            WallX(c, NCorrN, 20, W - e, IntT, false, new Op(27f, 1.4f, K.Door), new Op(41f, 1.2f, K.Door));
            WallZ(c, 34, NCorrN, D - e, IntT, false);

            // lobby columns at the corridor opening
            var M = c.M;
            foreach (float x in new[] { 19f, 23f, 27f, 31f })
            {
                c.structure.Cylinder(M.stone, new Vector3(x, 0, CorrS), 0.22f, H, 16, false);
                Col(c, "Column", new Vector3(x, H / 2, CorrS), new Vector3(0.44f, H, 0.44f));
            }
            // accent walls
            var b = c.structure; float ac = 0.01f;
            b.Box(M.paintAccentTeal, new Vector3(0.15f + ac, 1.5f, 6.6f), new Vector3(0.02f, 3f, 12.6f));     // lab front wall
            b.Box(M.paintAccentSlate, new Vector3(18 + IntT / 2 + ac, 1.5f, 6.6f), new Vector3(0.02f, 3f, 12.95f)); // lobby feature wall
            b.Box(M.paintAccentTeal, new Vector3(36f, 1.5f, 0.15f + ac), new Vector3(7.8f, 3f, 0.02f));     // conference
            b.Box(M.paintAccentTeal, new Vector3(24f, 1.5f, CorrN + IntT / 2 + ac), new Vector3(7.85f, 3f, 0.02f)); // kitchen
            b.Box(M.paintAccentSlate, new Vector3(27f, 1.5f, D - 0.15f - ac), new Vector3(13.8f, 3f, 0.02f));    // library
        }

        // ================================================================== floors, ceilings, roof
        static void BuildFloorsAndCeilings(Ctx c)
        {
            var M = c.M;
            foreach (var r in c.res.rooms)
            {
                var fb = new EvacMeshBuilder();
                fb.Box(r.floor, new Vector3(r.r.center.x, -0.05f, r.r.center.y), new Vector3(r.r.width, 0.1f, r.r.height), 0, true);
                fb.Commit(c.visual, "Floor_" + r.name.Replace(' ', '_'), false);
                var g = new GameObject("FloorCollider_" + r.name.Replace(' ', '_')); g.transform.SetParent(c.floorCol, false);
                g.transform.position = new Vector3(r.r.center.x, -0.1f, r.r.center.y);
                g.AddComponent<BoxCollider>().size = new Vector3(r.r.width, 0.2f, r.r.height);
                GameObjectUtility.SetStaticEditorFlags(g, StaticEditorFlags.NavigationStatic);
                // ceiling tiles (light panels added in BuildLights)
                c.ceiling.Box(M.ceiling, new Vector3(r.r.center.x, H + 0.025f, r.r.center.y), new Vector3(r.r.width, 0.05f, r.r.height), 0, false, true);
            }
            // roof slab with parapet (parapet is the exterior wall extension); stair void left dark
            c.ceiling.Box(M.roof, new Vector3(W / 2, H + 0.3f, D / 2), new Vector3(W + 0.3f, 0.5f, D + 0.3f), 0, true);
            // rooftop plant (HVAC units)
            c.ceiling.Box(M.metal, new Vector3(30, H + 1.0f, 8), new Vector3(3, 1.0f, 2));
            c.ceiling.Box(M.metal, new Vector3(36, H + 0.9f, 22), new Vector3(2.2f, 0.8f, 2.2f));
            c.ceiling.Box(M.metalDark, new Vector3(10, H + 0.7f, 24), new Vector3(4, 0.4f, 1.2f));
        }

        // ================================================================== furniture
        static void Furnish(Ctx c)
        {
            foreach (var r in c.res.rooms)
            {
                var b = new EvacMeshBuilder();
                var col = Child(c.collision, "Furniture_" + r.name.Replace(' ', '_'));
                switch (r.name)
                {
                    case "Training Lab": Lab(c, b, col); break;
                    case "Server & Storage": Server(c, b, col); break;
                    case "Reception Lobby": Lobby(c, b, col); break;
                    case "Conference Hall": Conference(c, b, col); break;
                    case "Stair Core B": Stairs(c, b, col); break;
                    case "Open-Plan Office": OpenOffice(c, b, col); break;
                    case "Kitchen & Break Room": Kitchen(c, b, col); break;
                    case "Library": Library(c, b, col); break;
                    case "Quiet Room": Quiet(c, b, col); break;
                    case "Main Corridor": case "North Corridor": case "Service Corridor": Corridor(c, b, r); break;
                    default: if (r.name.StartsWith("Office ")) PrivateOffice(c, b, col, r); break;
                }
                if (!b.Empty) b.Commit(c.visual, "Furniture_" + r.name.Replace(' ', '_').Replace("&", "and"));
            }
        }

        // --- reusable pieces (local frame: +z = the side a seated person faces) ---
        static void Desk(Ctx c, EvacMeshBuilder b, Transform col, Vector3 p, float yaw, float w = 1.6f, float d = 0.8f, bool monitor = true, bool chair = true)
        {
            var M = c.M;
            b.Box(M.deskTop, L(p, yaw, 0, 0.735f, 0), new Vector3(w, 0.03f, d), yaw);
            foreach (float sx in new[] { -1f, 1f }) b.Box(M.metalDark, L(p, yaw, sx * (w / 2 - 0.04f), 0.36f, 0), new Vector3(0.05f, 0.72f, d - 0.06f), yaw);
            b.Box(M.metalDark, L(p, yaw, 0, 0.45f, d / 2 - 0.04f), new Vector3(w - 0.1f, 0.4f, 0.02f), yaw);
            if (monitor)
            {
                b.Box(M.screen, L(p, yaw, 0, 1.08f, d / 2 - 0.15f), new Vector3(0.6f, 0.36f, 0.025f), yaw);
                b.Box(c.rng.NextDouble() < 0.6 ? M.screenOn : M.screen, L(p, yaw, 0, 1.08f, d / 2 - 0.165f), new Vector3(0.56f, 0.32f, 0.005f), yaw);
                b.Box(M.metalDark, L(p, yaw, 0, 0.84f, d / 2 - 0.13f), new Vector3(0.05f, 0.2f, 0.04f), yaw);
                b.Box(M.metalDark, L(p, yaw, 0, 0.755f, d / 2 - 0.14f), new Vector3(0.22f, 0.01f, 0.16f), yaw);
                b.Box(M.plastic, L(p, yaw, 0, 0.757f, -0.02f), new Vector3(0.44f, 0.015f, 0.14f), yaw);
            }
            Col(c, "Desk", L(p, yaw, 0, 0.375f, 0), new Vector3(w, 0.75f, d), yaw, col);
            if (chair) Chair(c, b, L(p, yaw, c.R(-0.15f, 0.15f), 0, -d / 2 - 0.3f), yaw + c.R(-20, 20));
        }

        static void Chair(Ctx c, EvacMeshBuilder b, Vector3 p, float yaw, Material fabric = null)
        {
            var M = c.M; fabric ??= M.fabricDark;
            b.Box(fabric, L(p, yaw, 0, 0.47f, 0), new Vector3(0.48f, 0.07f, 0.46f), yaw);
            b.Box(fabric, L(p, yaw, 0, 0.8f, -0.23f), new Vector3(0.46f, 0.5f, 0.06f), yaw);
            b.Box(M.metalDark, L(p, yaw, 0, 0.27f, 0), new Vector3(0.05f, 0.36f, 0.05f), yaw);
            for (int i = 0; i < 5; i++) { float a = yaw + i * 72; b.Box(M.metalDark, L(p, a, 0, 0.06f, 0.15f), new Vector3(0.04f, 0.03f, 0.3f), a); b.Box(M.rubber, L(p, a, 0, 0.025f, 0.29f), new Vector3(0.04f, 0.05f, 0.04f), a); }
            b.Box(M.metalDark, L(p, yaw, -0.25f, 0.62f, -0.02f), new Vector3(0.03f, 0.03f, 0.3f), yaw);
            b.Box(M.metalDark, L(p, yaw, 0.25f, 0.62f, -0.02f), new Vector3(0.03f, 0.03f, 0.3f), yaw);
        }

        static void SimpleChair(Ctx c, EvacMeshBuilder b, Vector3 p, float yaw, Material seat)
        {
            var M = c.M;
            b.Box(seat, L(p, yaw, 0, 0.46f, 0), new Vector3(0.44f, 0.04f, 0.42f), yaw);
            b.Box(seat, L(p, yaw, 0, 0.72f, -0.2f), new Vector3(0.42f, 0.32f, 0.03f), yaw);
            foreach (var (x, z) in new[] { (-0.19f, -0.18f), (0.19f, -0.18f), (-0.19f, 0.18f), (0.19f, 0.18f) }) b.Box(M.metal, L(p, yaw, x, 0.22f, z), new Vector3(0.025f, 0.44f, 0.025f), yaw);
        }

        static void Plant(Ctx c, EvacMeshBuilder b, Transform col, Vector3 p, float s = 1)
        {
            var M = c.M;
            b.Cylinder(M.pot, p, 0.22f * s, 0.5f * s, 12, true, 0.26f * s);
            for (int i = 0; i < 4; i++) b.Ellipsoid(M.plant, p + new Vector3(c.R(-0.12f, 0.12f) * s, (0.75f + i * 0.22f) * s, c.R(-0.12f, 0.12f) * s), new Vector3(0.3f, 0.26f, 0.3f) * s * c.R(0.8f, 1.1f), 8, 5);
            if (col) Col(c, "Planter", p + Vector3.up * 0.25f * s, new Vector3(0.5f, 0.5f, 0.5f) * s, 0, col);
        }

        static void Shelf(Ctx c, EvacMeshBuilder b, Transform col, Vector3 p, float yaw, float w = 1.8f, float h = 2.0f, float d = 0.4f, bool books = true)
        {
            var M = c.M;
            b.Box(M.woodDark, L(p, yaw, -w / 2 + 0.02f, h / 2, 0), new Vector3(0.04f, h, d), yaw);
            b.Box(M.woodDark, L(p, yaw, w / 2 - 0.02f, h / 2, 0), new Vector3(0.04f, h, d), yaw);
            b.Box(M.woodDark, L(p, yaw, 0, h / 2, -d / 2 + 0.01f), new Vector3(w, h, 0.02f), yaw);
            int rows = Mathf.RoundToInt(h / 0.4f);
            for (int i = 0; i <= rows; i++)
            {
                float y = 0.04f + i * (h - 0.06f) / rows;
                b.Box(M.woodDark, L(p, yaw, 0, y, 0), new Vector3(w - 0.04f, 0.025f, d), yaw);
                if (!books || i == rows) continue;
                float x = -w / 2 + 0.06f;
                while (x < w / 2 - 0.1f)
                {
                    float bw = c.R(0.025f, 0.06f), bh = c.R(0.2f, 0.32f);
                    var bm = c.rng.NextDouble() < 0.33 ? M.books : c.rng.NextDouble() < 0.5 ? M.fabricBlue : M.fabricRed;
                    if (c.rng.NextDouble() > 0.12) b.Box(bm, L(p, yaw, x + bw / 2, y + 0.0125f + bh / 2, 0.02f), new Vector3(bw, bh, d * 0.75f), yaw);
                    x += bw + 0.004f;
                }
            }
            Col(c, "Shelf", L(p, yaw, 0, h / 2, 0), new Vector3(w, h, d), yaw, col);
        }

        static void Sofa(Ctx c, EvacMeshBuilder b, Transform col, Vector3 p, float yaw, float w, Material fab)
        {
            b.Box(fab, L(p, yaw, 0, 0.22f, 0), new Vector3(w, 0.3f, 0.85f), yaw);
            b.Box(fab, L(p, yaw, 0, 0.42f, 0.05f), new Vector3(w - 0.3f, 0.12f, 0.7f), yaw);
            b.Box(fab, L(p, yaw, 0, 0.62f, -0.34f), new Vector3(w, 0.55f, 0.18f), yaw);
            b.Box(fab, L(p, yaw, -w / 2 + 0.1f, 0.5f, 0), new Vector3(0.2f, 0.32f, 0.85f), yaw);
            b.Box(fab, L(p, yaw, w / 2 - 0.1f, 0.5f, 0), new Vector3(0.2f, 0.32f, 0.85f), yaw);
            Col(c, "Sofa", L(p, yaw, 0, 0.45f, 0), new Vector3(w, 0.9f, 0.85f), yaw, col);
        }

        static void LowTable(Ctx c, EvacMeshBuilder b, Transform col, Vector3 p, float yaw, float w, float d)
        {
            var M = c.M;
            b.Box(M.woodDark, L(p, yaw, 0, 0.4f, 0), new Vector3(w, 0.04f, d), yaw);
            b.Box(M.metalDark, L(p, yaw, 0, 0.2f, 0), new Vector3(w * 0.7f, 0.38f, 0.06f), yaw);
            Col(c, "Table", L(p, yaw, 0, 0.21f, 0), new Vector3(w, 0.42f, d), yaw, col);
        }

        static void RoundTable(Ctx c, EvacMeshBuilder b, Transform col, Vector3 p, float r, int chairs, Material chairMat)
        {
            var M = c.M;
            b.Cylinder(M.plastic, p + Vector3.up * 0.72f, r, 0.03f, 20);
            b.Cylinder(M.metalDark, p, 0.04f, 0.72f, 8, false);
            b.Cylinder(M.metalDark, p, 0.28f, 0.02f, 16);
            Col(c, "RoundTable", p + Vector3.up * 0.37f, new Vector3(r * 1.6f, 0.75f, r * 1.6f), 45, col);
            for (int i = 0; i < chairs; i++) { float a = i * 360f / chairs + 20; var cp = p + Quaternion.Euler(0, a, 0) * Vector3.forward * (r + 0.32f); SimpleChair(c, b, cp, a + 180, chairMat); }
        }

        static void WallScreen(Ctx c, EvacMeshBuilder b, Vector3 p, float yaw, float w, float h, bool on)
        {
            var M = c.M;
            b.Box(M.screen, p, new Vector3(w, h, 0.05f), yaw);
            if (on) b.Box(M.screenOn, L(p, yaw, 0, 0, 0.027f), new Vector3(w - 0.06f, h - 0.06f, 0.004f), yaw);
        }

        // --- rooms ---
        static void Lab(Ctx c, EvacMeshBuilder b, Transform col)
        {
            var M = c.M;
            for (int row = 0; row < 4; row++)
                for (int k = 0; k < 2; k++)
                {
                    float x = 4.0f + row * 2.1f, z = 3.3f + k * 5.2f;
                    for (int s = 0; s < 2; s++) Desk(c, b, col, new Vector3(x, 0, z + (s - 0.5f) * 1.7f), -90, 1.6f, 0.7f, true);
                }
            b.Box(M.whiteboard, new Vector3(0.2f, 1.45f, 6.6f), new Vector3(0.03f, 1.2f, 3.6f));
            b.Box(M.metal, new Vector3(0.21f, 0.83f, 6.6f), new Vector3(0.06f, 0.03f, 3.6f));
            WallScreen(c, b, new Vector3(0.22f, 1.6f, 2.0f), 90, 1.6f, 0.9f, true);
            Desk(c, b, col, new Vector3(1.6f, 0, 10.5f), 90, 1.8f, 0.8f, true);
            Plant(c, b, col, new Vector3(11.3f, 0, 0.8f));
            Plant(c, b, col, new Vector3(11.3f, 0, 12.4f), 0.9f);
            Shelf(c, b, col, new Vector3(11.65f, 0, 6.6f), -90, 2.4f, 1.2f, 0.4f);
        }

        static void Server(Ctx c, EvacMeshBuilder b, Transform col)
        {
            var M = c.M;
            for (int i = 0; i < 6; i++)
                for (int s = 0; s < 2; s++)
                {
                    var p = new Vector3(15.0f + s * 2.0f, 0, 1.2f + i * 0.65f);
                    b.Box(M.metalDark, p + Vector3.up * 1.0f, new Vector3(0.9f, 2.0f, 0.6f));
                    for (int u = 0; u < 8; u++) b.Box(M.serverLed, p + new Vector3(s == 0 ? 0.452f : -0.452f, 0.4f + u * 0.2f, c.R(-0.2f, 0.2f)), new Vector3(0.004f, 0.012f, 0.03f));
                }
            Col(c, "ServerRow", new Vector3(15.0f, 1, 2.825f), new Vector3(0.9f, 2, 3.9f), 0, col);
            Col(c, "ServerRow", new Vector3(17.0f, 1, 2.825f), new Vector3(0.9f, 2, 3.9f), 0, col);
            Shelf(c, b, col, new Vector3(17.6f, 0, 9.5f), -90, 3.0f, 2.0f, 0.5f, false);
            for (int i = 0; i < 6; i++) b.Box(M.paving, new Vector3(17.55f, 0.3f + (i % 3) * 0.66f, 8.5f + (i / 3) * 1.4f), new Vector3(0.4f, 0.28f, 0.5f));
        }

        static void Lobby(Ctx c, EvacMeshBuilder b, Transform col)
        {
            var M = c.M;
            // reception desk (L shaped) facing the entrance
            var p = new Vector3(25f, 0, 8.2f);
            b.Box(M.woodDark, p + new Vector3(0, 0.55f, 0), new Vector3(4.2f, 1.1f, 0.7f));
            b.Box(M.counter, p + new Vector3(0, 1.12f, -0.1f), new Vector3(4.4f, 0.04f, 0.6f));
            b.Box(M.metal, p + new Vector3(0, 0.06f, -0.36f), new Vector3(4.2f, 0.12f, 0.02f));
            b.Box(M.woodDark, p + new Vector3(2.45f, 0.55f, 0.9f), new Vector3(0.7f, 1.1f, 2.4f));
            Col(c, "Reception", p + new Vector3(0, 0.55f, 0), new Vector3(4.4f, 1.1f, 0.8f), 0, col);
            Col(c, "Reception", p + new Vector3(2.45f, 0.55f, 0.9f), new Vector3(0.7f, 1.1f, 2.4f), 0, col);
            Chair(c, b, p + new Vector3(-0.8f, 0, 0.75f), 180); Chair(c, b, p + new Vector3(0.9f, 0, 0.75f), 170);
            b.Box(M.screen, p + new Vector3(-0.8f, 1.35f, 0.15f), new Vector3(0.5f, 0.32f, 0.02f), 180);
            // logo wall behind reception
            b.Box(M.woodDark, new Vector3(25f, 2.1f, CorrS - IntT / 2 - 0.04f), new Vector3(7.5f, 1.3f, 0.06f));
            // waiting area
            Sofa(c, b, col, new Vector3(20.6f, 0, 4.2f), 90, 2.2f, M.fabricBlue);
            Sofa(c, b, col, new Vector3(22.7f, 0, 2.2f), 0, 2.0f, M.fabricBlue);
            LowTable(c, b, col, new Vector3(22.4f, 0, 4.2f), 0, 1.1f, 0.6f);
            Sofa(c, b, col, new Vector3(30.2f, 0, 4.0f), -90, 2.2f, M.fabricRed);
            LowTable(c, b, col, new Vector3(28.6f, 0, 4.0f), 90, 1.0f, 0.6f);
            Plant(c, b, col, new Vector3(18.7f, 0, 0.8f), 1.3f); Plant(c, b, col, new Vector3(31.3f, 0, 0.8f), 1.3f);
            Plant(c, b, col, new Vector3(18.7f, 0, 12.2f), 1.1f); Plant(c, b, col, new Vector3(31.3f, 0, 12.2f), 1.1f);
            // feature screen on the slate wall + evacuation plan board
            WallScreen(c, b, new Vector3(18.25f, 1.8f, 7.5f), 90, 2.4f, 1.35f, true);
            b.Box(M.signPlaque, new Vector3(31.9f, 1.5f, 9.5f), new Vector3(0.02f, 0.9f, 1.3f));
            b.Box(M.plastic, new Vector3(31.88f, 1.5f, 9.5f), new Vector3(0.005f, 0.8f, 1.2f));
            // entrance mats
            b.FloorQuad(M.rubber, new Vector3(25f, 0.003f, 1.2f), new Vector2(3.0f, 1.8f));
        }

        static void Conference(Ctx c, EvacMeshBuilder b, Transform col)
        {
            var M = c.M;
            var p = new Vector3(36f, 0, 6.8f);
            b.Box(M.woodDark, p + Vector3.up * 0.74f, new Vector3(1.5f, 0.05f, 6.2f));
            b.Box(M.metalDark, p + Vector3.up * 0.36f + Vector3.forward * 2.2f, new Vector3(0.9f, 0.72f, 0.1f));
            b.Box(M.metalDark, p + Vector3.up * 0.36f - Vector3.forward * 2.2f, new Vector3(0.9f, 0.72f, 0.1f));
            Col(c, "ConfTable", p + Vector3.up * 0.38f, new Vector3(1.5f, 0.76f, 6.2f), 0, col);
            for (int i = 0; i < 6; i++)
            {
                float z = p.z - 2.6f + i * 1.04f;
                Chair(c, b, new Vector3(p.x - 1.12f, 0, z), 90 + c.R(-12, 12), M.fabricDark);
                Chair(c, b, new Vector3(p.x + 1.12f, 0, z), -90 + c.R(-12, 12), M.fabricDark);
            }
            Chair(c, b, new Vector3(p.x, 0, p.z + 3.5f), 180, M.fabricDark);
            WallScreen(c, b, new Vector3(36f, 1.55f, 0.2f), 0, 2.6f, 1.45f, true);
            b.Box(M.woodDark, new Vector3(39.65f, 0.45f, 6.8f), new Vector3(0.5f, 0.9f, 3.2f));
            Col(c, "Credenza", new Vector3(39.65f, 0.45f, 6.8f), new Vector3(0.5f, 0.9f, 3.2f), 0, col);
            Plant(c, b, col, new Vector3(32.6f, 0, 12.5f)); Plant(c, b, col, new Vector3(39.4f, 0, 12.5f));
        }

        static void Stairs(Ctx c, EvacMeshBuilder b, Transform col)
        {
            var M = c.M;
            // two flights with a landing, rising to the upper floor (obstacle in plan, visual climb)
            int steps = 10; float rise = 1.5f / steps, run = 0.3f;
            for (int i = 0; i < steps; i++)
            {
                b.Box(M.concrete, new Vector3(42.6f, rise * (i + 0.5f), 2.0f + i * run), new Vector3(1.4f, rise, run));
                b.Box(M.metal, new Vector3(42.6f, rise * (i + 1) + 0.005f, 2.0f + i * run + run / 2 - 0.02f), new Vector3(1.4f, 0.01f, 0.04f));
                b.Box(M.concrete, new Vector3(45.4f, 1.5f + rise * (i + 0.5f), 2.0f + (steps - 1 - i) * run), new Vector3(1.4f, rise, run));
            }
            b.Box(M.concrete, new Vector3(44.0f, 0.75f, 5.75f), new Vector3(4.2f, 1.5f, 1.5f));
            b.Box(M.concrete, new Vector3(45.4f, 0.75f, 3.35f), new Vector3(1.4f, 1.5f, 3.0f));
            b.Box(M.concrete, new Vector3(44.0f, 1.6f, 3.35f), new Vector3(0.2f, 3.2f, 3.0f));
            foreach (float x in new[] { 41.9f, 46.1f }) b.Box(M.metal, new Vector3(x, 1.0f + (x < 44 ? 0.7f : 2.0f), 3.5f), new Vector3(0.04f, 0.04f, 3.2f));
            Col(c, "StairRun", new Vector3(44.0f, 1.5f, 4.2f), new Vector3(4.2f, 3.0f, 4.6f), 0, col);
            // fire hose reel cabinet + extinguisher
            b.Box(M.redPaint, new Vector3(47.8f, 1.3f, 11.0f), new Vector3(0.2f, 0.9f, 0.7f));
            b.Cylinder(M.redPaint, new Vector3(47.75f, 0.5f, 9.8f), 0.08f, 0.5f, 10);
            b.FloorQuad(M.markerGreen, new Vector3(44f, 0.004f, 12.2f), new Vector2(1.3f, 0.12f));
        }

        static void OpenOffice(Ctx c, EvacMeshBuilder b, Transform col)
        {
            var M = c.M;
            // 3 x 2 clusters of four desks with fabric screens; 1.6 m aisles between clusters
            for (int ix = 0; ix < 3; ix++)
                for (int iz = 0; iz < 2; iz++)
                {
                    var p = new Vector3(3.4f + ix * 5.6f, 0, 19.6f + iz * 5.2f);
                    for (int s = 0; s < 2; s++)
                    {
                        Desk(c, b, col, p + new Vector3(s == 0 ? -0.82f : 0.82f, 0, -0.42f), 180, 1.6f, 0.8f);
                        Desk(c, b, col, p + new Vector3(s == 0 ? -0.82f : 0.82f, 0, 0.42f), 0, 1.6f, 0.8f);
                    }
                    b.Box(M.fabricBlue, p + new Vector3(0, 1.0f, 0), new Vector3(3.3f, 0.55f, 0.04f));
                    b.Box(M.fabricBlue, p + new Vector3(0, 1.0f, 0), new Vector3(0.04f, 0.55f, 1.6f));
                }
            // printer station, lockers, plants, meeting pod
            b.Box(M.plastic, new Vector3(19.4f, 0.55f, 18.0f), new Vector3(0.7f, 1.1f, 0.6f));
            b.Box(M.metalDark, new Vector3(19.4f, 1.12f, 18.0f), new Vector3(0.6f, 0.06f, 0.5f));
            Col(c, "Printer", new Vector3(19.4f, 0.55f, 18.0f), new Vector3(0.7f, 1.1f, 0.6f), 0, col);
            for (int i = 0; i < 8; i++) b.Box(i % 2 == 0 ? M.metal : M.metalDark, new Vector3(1.2f + i * 0.5f, 0.95f, 29.55f), new Vector3(0.48f, 1.9f, 0.5f));
            Col(c, "Lockers", new Vector3(2.95f, 0.95f, 29.55f), new Vector3(4.0f, 1.9f, 0.5f), 0, col);
            RoundTable(c, b, col, new Vector3(15.5f, 0, 28.3f), 0.6f, 4, M.fabricRed);
            Plant(c, b, col, new Vector3(0.7f, 0, 17.4f), 1.2f); Plant(c, b, col, new Vector3(19.3f, 0, 29.3f), 1.2f); Plant(c, b, col, new Vector3(11.2f, 0, 29.3f));
            WallScreen(c, b, new Vector3(0.22f, 1.7f, 22.3f), 90, 1.8f, 1.0f, true);
        }

        static void Kitchen(Ctx c, EvacMeshBuilder b, Transform col)
        {
            var M = c.M;
            // counter run along the west wall + upper cabinets + fridge
            b.Box(M.kitchen, new Vector3(20.4f, 0.45f, 20.0f), new Vector3(0.6f, 0.9f, 4.8f));
            b.Box(M.counter, new Vector3(20.42f, 0.92f, 20.0f), new Vector3(0.64f, 0.04f, 4.84f));
            b.Box(M.kitchen, new Vector3(20.25f, 1.95f, 20.4f), new Vector3(0.35f, 0.7f, 4.0f));
            b.Box(M.metal, new Vector3(20.4f, 0.94f, 19.0f), new Vector3(0.45f, 0.02f, 0.6f));
            b.Box(M.metal, new Vector3(20.45f, 1.0f, 23.0f), new Vector3(0.7f, 2.0f, 0.75f));
            Col(c, "Counter", new Vector3(20.4f, 0.5f, 20.35f), new Vector3(0.7f, 1.0f, 5.6f), 0, col);
            b.Box(M.metalDark, new Vector3(27.55f, 0.9f, 17.6f), new Vector3(0.8f, 1.8f, 0.8f));
            b.Box(M.screenOn, new Vector3(27.14f, 1.2f, 17.6f), new Vector3(0.005f, 0.7f, 0.6f));
            Col(c, "Vending", new Vector3(27.55f, 0.9f, 17.6f), new Vector3(0.8f, 1.8f, 0.8f), 0, col);
            RoundTable(c, b, col, new Vector3(23.2f, 0, 18.6f), 0.55f, 4, M.fabricRed);
            RoundTable(c, b, col, new Vector3(25.8f, 0, 21.4f), 0.55f, 4, M.fabricBlue);
            RoundTable(c, b, col, new Vector3(23.0f, 0, 21.8f), 0.5f, 3, M.fabricRed);
            Plant(c, b, col, new Vector3(27.4f, 0, 23.0f), 0.9f);
        }

        static void PrivateOffice(Ctx c, EvacMeshBuilder b, Transform col, RoomDef r)
        {
            var M = c.M; float cx = r.r.center.x, z0 = r.r.yMin, z1 = r.r.yMax;
            Desk(c, b, col, new Vector3(cx + 0.6f, 0, z1 - 1.6f), 180, 1.8f, 0.85f);
            SimpleChair(c, b, new Vector3(cx + 0.2f, 0, z1 - 2.6f), 0, M.fabricBlue);
            SimpleChair(c, b, new Vector3(cx + 1.0f, 0, z1 - 2.6f), 0, M.fabricBlue);
            Shelf(c, b, col, new Vector3(r.r.xMin + 0.3f, 0, (z0 + z1) / 2 + 0.6f), 90, 2.0f, 1.9f, 0.4f);
            Plant(c, b, col, new Vector3(r.r.xMax - 0.5f, 0, z0 + 0.9f), 0.9f);
            b.Box(M.whiteboard, new Vector3(r.r.xMax - 0.09f, 1.5f, (z0 + z1) / 2), new Vector3(0.02f, 0.9f, 1.6f));
        }

        static void Library(Ctx c, EvacMeshBuilder b, Transform col)
        {
            var M = c.M;
            for (int i = 0; i < 4; i++) Shelf(c, b, col, new Vector3(21.6f + i * 1.9f, 0, 27.9f), 90, 3.0f, 2.1f, 0.45f);
            for (int i = 0; i < 2; i++)
            {
                var p = new Vector3(30.0f, 0, 26.8f + i * 2.0f);
                b.Box(M.deskTop, p + Vector3.up * 0.74f, new Vector3(2.4f, 0.04f, 0.9f));
                b.Box(M.metalDark, p + Vector3.up * 0.36f + Vector3.right * 1.0f, new Vector3(0.06f, 0.72f, 0.8f));
                b.Box(M.metalDark, p + Vector3.up * 0.36f - Vector3.right * 1.0f, new Vector3(0.06f, 0.72f, 0.8f));
                Col(c, "ReadingTable", p + Vector3.up * 0.38f, new Vector3(2.4f, 0.76f, 0.9f), 0, col);
                for (int s = 0; s < 3; s++) { SimpleChair(c, b, p + new Vector3(-0.8f + s * 0.8f, 0, -0.65f), 0, M.woodDark); SimpleChair(c, b, p + new Vector3(-0.8f + s * 0.8f, 0, 0.65f), 180, M.woodDark); }
                b.Cylinder(M.metal, p + new Vector3(0, 0.76f, 0), 0.06f, 0.35f, 8, true, 0.12f);
            }
            Plant(c, b, col, new Vector3(33.4f, 0, 29.3f));
        }

        static void Quiet(Ctx c, EvacMeshBuilder b, Transform col)
        {
            var M = c.M;
            Sofa(c, b, col, new Vector3(38f, 0, 29.3f), 180, 2.6f, M.fabricBlue);
            Sofa(c, b, col, new Vector3(44f, 0, 29.3f), 180, 2.6f, M.fabricRed);
            LowTable(c, b, col, new Vector3(38f, 0, 28.0f), 0, 1.3f, 0.7f);
            LowTable(c, b, col, new Vector3(44f, 0, 28.0f), 0, 1.3f, 0.7f);
            for (int i = 0; i < 3; i++) Chair(c, b, new Vector3(36.0f + i * 4.2f, 0, 26.6f), 160 + i * 20, M.fabricDark);
            Plant(c, b, col, new Vector3(34.6f, 0, 29.3f), 1.2f); Plant(c, b, col, new Vector3(47.4f, 0, 26.2f), 1.1f);
            b.Box(M.woodDark, new Vector3(41f, 0.01f, 27.8f), new Vector3(6f, 0.012f, 3f)); // rug-like inlay
        }

        static void Corridor(Ctx c, EvacMeshBuilder b, RoomDef r)
        {
            var M = c.M;
            if (r.name == "Main Corridor")
            {
                // fire extinguisher points, notice boards, benches, floor wayfinding stripe
                foreach (float x in new[] { 9.5f, 33.8f })
                {
                    b.Box(M.redPaint, new Vector3(x, 1.1f, CorrN - 0.12f), new Vector3(0.5f, 0.75f, 0.1f));
                    b.Cylinder(M.redPaint, new Vector3(x, 0.45f, CorrN - 0.15f), 0.08f, 0.55f, 10);
                }
                b.Box(M.signPlaque, new Vector3(10.5f, 1.5f, CorrS + 0.09f), new Vector3(1.4f, 0.9f, 0.02f));
                b.Box(M.plastic, new Vector3(10.5f, 1.5f, CorrS + 0.1f), new Vector3(1.3f, 0.8f, 0.005f));
                b.Box(M.woodDark, new Vector3(40.5f, 0.45f, CorrN - 0.35f), new Vector3(1.6f, 0.06f, 0.4f));
                b.Box(M.metalDark, new Vector3(40.5f, 0.22f, CorrN - 0.35f), new Vector3(1.5f, 0.44f, 0.05f));
                b.FloorQuad(M.markerGreen, new Vector3(W / 2, 0.003f, 15f), new Vector2(W - 1f, 0.08f));
            }
        }

        // ================================================================== signage
        static TMPro.TextMeshPro Text3D(Ctx c, string text, Vector3 pos, float yaw, float size, Color col, Transform parent = null, TMPro.FontStyles style = TMPro.FontStyles.Bold)
        {
            var g = new GameObject("Text_" + text.Replace(' ', '_').Replace('\n', '_'));
            g.transform.SetParent(parent ? parent : c.signage, false);
            g.transform.position = pos; g.transform.rotation = Quaternion.Euler(0, yaw, 0);
            var t = g.AddComponent<TMPro.TextMeshPro>();
            t.text = text; t.fontSize = size; t.color = col; t.alignment = TMPro.TextAlignmentOptions.Center; t.fontStyle = style;
            t.textWrappingMode = TMPro.TextWrappingModes.NoWrap; t.rectTransform.sizeDelta = new Vector2(4, 1);
            var mr = g.GetComponent<MeshRenderer>(); mr.shadowCastingMode = ShadowCastingMode.Off;
            return t;
        }

        static void Plaque(Ctx c, EvacMeshBuilder b, string number, string name, Vector3 pos, float yaw)
        {
            b.Box(c.M.signPlaque, pos, new Vector3(0.36f, 0.26f, 0.02f), yaw);
            var fwd = Quaternion.Euler(0, yaw, 0) * Vector3.back;
            Text3D(c, number, pos + fwd * 0.012f + Vector3.up * 0.05f, yaw, 1.1f, Color.white);
            Text3D(c, name.ToUpperInvariant(), pos + fwd * 0.012f - Vector3.up * 0.06f, yaw, 0.38f, new Color(0.75f, 0.82f, 0.88f), null, TMPro.FontStyles.Normal);
        }

        static void BuildSignage(Ctx c)
        {
            var b = new EvacMeshBuilder();
            // room plaques beside doors (yaw so the text faces the corridor)
            Plaque(c, b, "101", "Training Lab", new Vector3(7.0f, 1.5f, CorrS + 0.09f), 180);
            Plaque(c, b, "102", "Server & Storage", new Vector3(16.9f, 1.5f, CorrS + 0.09f), 180);
            Plaque(c, b, "104", "Conference Hall", new Vector3(37.3f, 1.5f, CorrS + 0.09f), 180);
            Plaque(c, b, "S2", "Stair Core B", new Vector3(45.1f, 1.5f, CorrS + 0.09f), 180);
            Plaque(c, b, "201", "Open-Plan Office", new Vector3(6.3f, 1.5f, CorrN - 0.09f), 0);
            Plaque(c, b, "202", "Kitchen", new Vector3(25.2f, 1.5f, CorrN - 0.09f), 0);
            Plaque(c, b, "203", "Office", new Vector3(33.4f, 1.5f, CorrN - 0.09f), 0);
            Plaque(c, b, "204", "Office", new Vector3(39.6f, 1.5f, CorrN - 0.09f), 0);
            Plaque(c, b, "205", "Office", new Vector3(45.8f, 1.5f, CorrN - 0.09f), 0);
            Plaque(c, b, "206", "Library", new Vector3(28.2f, 1.5f, NCorrN - 0.09f), 0);
            Plaque(c, b, "207", "Quiet Room", new Vector3(42.0f, 1.5f, NCorrN - 0.09f), 0);
            // lobby identity wall
            Text3D(c, "NORTHGATE RESEARCH CENTRE", new Vector3(25f, 2.35f, CorrS - IntT / 2 - 0.08f), 0, 3.0f, new Color(0.92f, 0.94f, 0.96f));
            Text3D(c, "LEVEL 1  ·  RECEPTION", new Vector3(25f, 1.85f, CorrS - IntT / 2 - 0.08f), 0, 1.6f, new Color(0.55f, 0.75f, 0.8f), null, TMPro.FontStyles.Normal);
            Text3D(c, "EVACUATION PLAN\nYOU ARE HERE", new Vector3(31.86f, 2.08f, 9.5f), 90, 0.8f, new Color(0.9f, 0.9f, 0.9f));
            // hanging exit direction signs: each face names the exit ahead of the person reading it
            void Hanging(Vector3 p, float yaw, string plusSide, string minusSide)
            {
                b.Box(c.M.metalDark, p + Vector3.up * 0.32f, new Vector3(0.02f, 0.3f, 0.02f), yaw);
                b.Box(c.M.exitSign, p, new Vector3(0.9f, 0.3f, 0.05f), yaw);
                var f = Quaternion.Euler(0, yaw, 0) * Vector3.forward;
                Text3D(c, plusSide, p + f * 0.03f, yaw + 180, 1.3f, Color.white);
                Text3D(c, minusSide, p - f * 0.03f, yaw, 1.3f, Color.white);
            }
            Hanging(new Vector3(6f, 2.6f, 15f), 90, "EXIT B  ^", "EXIT A  ^");
            Hanging(new Vector3(42f, 2.6f, 15f), 90, "EXIT A  ^", "EXIT C  ^");
            Hanging(new Vector3(25f, 2.6f, 15f), 0, "EXIT A  ^", "EXIT D  ^");
            Hanging(new Vector3(30f, 2.6f, 24.5f), 90, "EXIT D  ^", "EXIT F  ^");
            Hanging(new Vector3(10f, 2.6f, 26.5f), 0, "EXIT B  ^", "EXIT D  ^");
            Hanging(new Vector3(13f, 2.6f, 6.5f), 0, "EXIT E  ^", "EXIT B  ^");
            b.Commit(c.visual, "Signage Panels", false);
        }

        // ================================================================== lights
        static void BuildLights(Ctx c)
        {
            var M = c.M;
            foreach (var r in c.res.rooms)
            {
                bool corridor = r.name.Contains("Corridor") || r.name.Contains("Passage");
                float spacing = corridor ? 6f : 6.2f;
                int nx = Mathf.Max(1, Mathf.RoundToInt(r.r.width / spacing)), nz = Mathf.Max(1, Mathf.RoundToInt(r.r.height / spacing));
                for (int ix = 0; ix < nx; ix++)
                    for (int iz = 0; iz < nz; iz++)
                    {
                        float x = r.r.xMin + r.r.width * (ix + 0.5f) / nx, z = r.r.yMin + r.r.height * (iz + 0.5f) / nz;
                        // panel fitting(s)
                        if (corridor) c.emissive.Box(M.emissivePanel, new Vector3(x, H - 0.01f, z), r.r.width > r.r.height ? new Vector3(2.4f, 0.03f, 0.3f) : new Vector3(0.3f, 0.03f, 1.6f));
                        else for (int k = -1; k <= 1; k += 2) c.emissive.Box(M.emissivePanel, new Vector3(x + k * 0.9f, H - 0.01f, z), new Vector3(0.6f, 0.03f, 1.2f));
                        var g = new GameObject($"Light_{r.number}{r.name.Replace(' ', '_')}_{ix}{iz}"); g.transform.SetParent(c.res.lightsRoot, false);
                        g.transform.position = new Vector3(x, H - 0.25f, z);
                        var l = g.AddComponent<Light>(); l.type = LightType.Point;
                        l.range = corridor ? 7.5f : 8.5f; l.intensity = corridor ? 2.0f : 2.5f;
                        l.color = r.name.Contains("Server") ? new Color(0.85f, 0.92f, 1f) : new Color(1f, 0.95f, 0.88f);
                        l.shadows = LightShadows.None; l.lightmapBakeType = LightmapBakeType.Realtime;
                        c.res.roomLights.Add(l);
                    }
            }
        }

        // ================================================================== exits
        static void DefineExits(Ctx c)
        {
            void E(string id, string name, float x, float z, Vector3 inward, bool alongX) => c.res.exits.Add(new ExitDef { id = id, name = name, outside = new Vector3(x, 0, z), inward = inward, alongX = alongX });
            const float o = 0.75f;
            E("A", "Main Entrance", 25f, -o, Vector3.forward, true);
            E("B", "West", -o, 15f, Vector3.right, false);
            E("C", "East", W + o, 15f, Vector3.left, false);
            E("D", "North", 8f, D + o, Vector3.back, true);
            E("E", "South Service", 13f, -o, Vector3.forward, true);
            E("F", "North East", W + o, 24.5f, Vector3.left, false);
        }
    }
}
