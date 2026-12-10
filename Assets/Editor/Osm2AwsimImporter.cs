// osm2awsim Unity importer.
//
// Put this file in  Assets/Editor/  of the AWSIM Unity project, then use the
// menu  OSM2AWSIM > Import Environment...  and pick the exported "awsim" folder.
//
// It builds one GameObject per chunk and material (MeshFilter + MeshRenderer +
// MeshCollider), saves meshes and materials under Assets/Osm2Awsim/<name>/ and
// creates a prefab.  The ground of every chunk is a Unity Terrain made from the
// exported height map (the ground mesh in the OBJ file is then left out), and
// every bridge and tunnel is a GameObject of its own next to the chunks.
// Vertices are placed with AWSIM's own convention
//     unity = (-north, up, east)         (Ros2Utility.Ros2ToUnityPosition)
// so the Lanelet2 map lines up once the MGRS offset printed at the end is set.
//
// The script reads the OBJ files itself instead of relying on Unity's OBJ
// importer, so the result does not depend on importer settings.
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public static class Osm2AwsimImporter
{
    [Serializable] class Vec { public float x; public float y; public float z; }
    [Serializable]
    class ChunkInfo
    {
        public string id; public string file; public int vertices; public int triangles;
        public string terrain; public float x; public float y;   // height map; east and north of the south-west corner
    }
    [Serializable] class TerrainInfo { public int resolution; public float bottom; public float height; }
    [Serializable] class MaterialInfo { public string name; public float r; public float g; public float b; }
    [Serializable] class LightInfo { public long linestring; public Vec position; public float yaw; }
    [Serializable]
    class Env
    {
        public string name;
        public string mgrs_grid_zone;
        public Vec mgrs_offset;
        public string driving_side;
        public float chunk_size;
        public ChunkInfo[] chunks;
        public ChunkInfo[] structures;
        public TerrainInfo terrain;
        public MaterialInfo[] materials;
        public LightInfo[] traffic_lights;
    }

    static readonly HashSet<string> NoCollider = new HashSet<string> { "marking", "bulb_red", "bulb_yellow", "bulb_green", "tree_leaves" };
    static readonly HashSet<string> GroundLike = new HashSet<string> { "ground", "road", "curb" };

    [MenuItem("OSM2AWSIM/Import Environment...")]
    public static void Import()
    {
        string dir = EditorUtility.OpenFolderPanel("Select the exported 'awsim' folder", "", "");
        if (string.IsNullOrEmpty(dir)) return;
        EditorUtility.DisplayDialog("OSM2AWSIM", ImportFrom(dir), "OK");
    }

    // The import without any dialog, for scripts; returns the text the menu item shows at the end.
    public static string ImportFrom(string dir)
    {
        string envPath = Path.Combine(dir, "environment.json");
        if (!File.Exists(envPath)) return "environment.json was not found in:\n" + dir;
        Env env = JsonUtility.FromJson<Env>(File.ReadAllText(envPath));
        string safe = MakeSafe(env.name);
        string assetDir = "Assets/Osm2Awsim/" + safe;
        Directory.CreateDirectory(assetDir + "/Meshes");
        Directory.CreateDirectory(assetDir + "/Materials");
        Directory.CreateDirectory(assetDir + "/Terrain");
        AssetDatabase.Refresh();

        Shader shader = FindShader();
        var materials = new Dictionary<string, Material>();
        Color ground = Color.gray;
        foreach (MaterialInfo m in env.materials)
        {
            var mat = new Material(shader) { name = m.name };
            var color = new Color(m.r, m.g, m.b, 1f);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.1f);
            if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.1f);
            AssetDatabase.CreateAsset(mat, assetDir + "/Materials/" + m.name + ".mat");
            materials[m.name] = mat;
            if (m.name == "ground") ground = color;
        }

        var root = new GameObject("Environment_" + safe);
        int groundLayer = LayerMask.NameToLayer("Ground");
        int triangles = 0;
        bool asTerrain = env.terrain != null && env.terrain.resolution > 0;   // exports before height maps: ground mesh
        TerrainLayer layer = null;
        if (asTerrain)
        {
            var tex = new Texture2D(4, 4) { name = "ground" };
            var fill = new Color[16];
            ground.a = 0f;   // terrain shaders read the smoothness from the alpha: 0 = matt
            for (int i = 0; i < 16; i++) fill[i] = ground;
            tex.SetPixels(fill);
            tex.Apply();
            AssetDatabase.CreateAsset(tex, assetDir + "/Terrain/ground.asset");
            layer = new TerrainLayer { diffuseTexture = tex, tileSize = new Vector2(4f, 4f), smoothness = 0f };
            AssetDatabase.CreateAsset(layer, assetDir + "/Terrain/ground.terrainlayer");
        }
        ChunkInfo[] structures = env.structures ?? new ChunkInfo[0];
        try
        {
            for (int i = 0; i < env.chunks.Length; i++)
            {
                ChunkInfo c = env.chunks[i];
                EditorUtility.DisplayProgressBar("OSM2AWSIM", "Importing chunk " + c.id, (float)i / env.chunks.Length);
                bool terrain = asTerrain && !string.IsNullOrEmpty(c.terrain) && File.Exists(Path.Combine(dir, c.terrain));
                triangles += ImportChunk(Path.Combine(dir, c.file), "chunk_" + c.id, root.transform, materials, assetDir,
                                         groundLayer, terrain);
                if (terrain)
                    ImportTerrain(Path.Combine(dir, c.terrain), c, env, root.transform.Find("chunk_" + c.id), assetDir,
                                  layer, groundLayer);
            }
            foreach (ChunkInfo s in structures)   // "bridge_<n>", "tunnel_<n>"
                triangles += ImportChunk(Path.Combine(dir, s.file), s.id, root.transform, materials, assetDir, groundLayer, false);
        }
        finally
        {
            EditorUtility.ClearProgressBar();
        }

        if (env.traffic_lights != null && env.traffic_lights.Length > 0)
        {
            var holder = new GameObject("TrafficLightPlaceholders");
            holder.transform.SetParent(root.transform, false);
            foreach (LightInfo tl in env.traffic_lights)
            {
                var go = new GameObject("TrafficLight_" + tl.linestring);
                go.transform.SetParent(holder.transform, false);
                go.transform.localPosition = new Vector3(tl.position.x, tl.position.y, tl.position.z);
                go.transform.localRotation = Quaternion.Euler(0f, tl.yaw, 0f);
            }
        }

        AssetDatabase.SaveAssets();
        string prefabPath = assetDir + "/" + root.name + ".prefab";
        PrefabUtility.SaveAsPrefabAssetAndConnect(root, prefabPath, InteractionMode.AutomatedAction);
        Selection.activeGameObject = root;

        string msg = "Imported " + env.chunks.Length + " chunks" + (asTerrain ? " (ground as Terrain), " : ", ") +
                     structures.Length + " bridges and tunnels, " + triangles + " triangles.\n\n" +
                     "Set AWSIM's MGRS reference to:\n" +
                     "  position  x = " + env.mgrs_offset.x.ToString(CultureInfo.InvariantCulture) +
                     "   y = " + env.mgrs_offset.y.ToString(CultureInfo.InvariantCulture) +
                     "   z = " + env.mgrs_offset.z.ToString(CultureInfo.InvariantCulture) + "\n" +
                     "  grid zone  " + env.mgrs_grid_zone + "\n\n" +
                     "Then load autoware_map/lanelet2_map.osm with AWSIM's Lanelet loader.\n" +
                     "TrafficLightPlaceholders marks where AWSIM traffic light prefabs belong.";
        Debug.Log("[OSM2AWSIM] " + msg);
        return msg;
    }

    static Shader FindShader()
    {
        RenderPipelineAsset rp = GraphicsSettings.currentRenderPipeline;
        if (rp != null && rp.defaultShader != null) return rp.defaultShader;
        return Shader.Find("Standard");
    }

    static string MakeSafe(string name)
    {
        if (string.IsNullOrEmpty(name)) return "map";
        var chars = name.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (!char.IsLetterOrDigit(chars[i]) && chars[i] != '_' && chars[i] != '-') chars[i] = '_';
        }
        return new string(chars);
    }

    // Rows of the file run east (Unity z) and columns from north to south (Unity x = -north), which is the
    // order of TerrainData.SetHeights: heights[z, x].  One byte per quad follows, 0 where the terrain is cut open.
    static void ImportTerrain(string rawPath, ChunkInfo c, Env env, Transform parent, string assetDir,
                              TerrainLayer layer, int groundLayer)
    {
        int n = env.terrain.resolution;
        byte[] raw = File.ReadAllBytes(rawPath);
        if (raw.Length != n * n * 2 + (n - 1) * (n - 1))
        {
            Debug.LogWarning("[OSM2AWSIM] wrong size, terrain skipped: " + rawPath);
            return;
        }
        var heights = new float[n, n];
        for (int z = 0, k = 0; z < n; z++)
            for (int x = 0; x < n; x++, k += 2)
                heights[z, x] = (raw[k] | (raw[k + 1] << 8)) / 65535f;
        var solid = new bool[n - 1, n - 1];
        bool open = false;
        for (int z = 0, k = n * n * 2; z < n - 1; z++)
            for (int x = 0; x < n - 1; x++, k++)
            {
                solid[z, x] = raw[k] != 0;
                open |= raw[k] == 0;
            }

        var data = new TerrainData { name = "terrain_" + c.id };
        data.heightmapResolution = n;   // before size: setting the resolution rescales the size
        data.size = new Vector3(env.chunk_size, env.terrain.height, env.chunk_size);
        data.SetHeights(0, 0, heights);
        if (open) data.SetHoles(0, 0, solid);
        data.terrainLayers = new[] { layer };
        AssetDatabase.CreateAsset(data, assetDir + "/Terrain/" + data.name + ".asset");

        GameObject go = Terrain.CreateTerrainGameObject(data);   // comes with a TerrainCollider
        go.name = "terrain";
        go.isStatic = true;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = new Vector3(-(c.y + env.chunk_size), env.terrain.bottom, c.x);
        if (groundLayer >= 0) go.layer = groundLayer;
        var t = go.GetComponent<Terrain>();
        t.heightmapPixelError = 1f;     // the road lies 15 cm above it: no coarse far-away terrain poking through
        RenderPipelineAsset rp = GraphicsSettings.currentRenderPipeline;
        if (rp != null && rp.defaultTerrainMaterial != null) t.materialTemplate = rp.defaultTerrainMaterial;
    }

    static int ImportChunk(string objPath, string name, Transform parent, Dictionary<string, Material> materials,
                           string assetDir, int groundLayer, bool skipGround)
    {
        if (!File.Exists(objPath))
        {
            Debug.LogWarning("[OSM2AWSIM] missing mesh file " + objPath);
            return 0;
        }
        var positions = new List<Vector3>();
        var uvs = new List<Vector2>();
        var groups = new Dictionary<string, List<int>>();
        List<int> current = null;
        CultureInfo inv = CultureInfo.InvariantCulture;
        foreach (string line in File.ReadLines(objPath))
        {
            if (line.Length < 3) continue;
            if (line[0] == 'v' && line[1] == ' ')
            {
                string[] p = line.Split(' ');
                // file axes: X = north, Y = up, Z = east  ->  unity (-north, up, east)
                positions.Add(new Vector3(-float.Parse(p[1], inv), float.Parse(p[2], inv), float.Parse(p[3], inv)));
            }
            else if (line[0] == 'v' && line[1] == 't')
            {
                string[] p = line.Split(' ');
                uvs.Add(new Vector2(float.Parse(p[1], inv), float.Parse(p[2], inv)));
            }
            else if (line.StartsWith("usemtl "))
            {
                string key = line.Substring(7).Trim();
                if (!groups.TryGetValue(key, out current))
                {
                    current = new List<int>();
                    groups[key] = current;
                }
            }
            else if (line[0] == 'f' && line[1] == ' ' && current != null)
            {
                string[] p = line.Split(' ');
                int a = FaceIndex(p[1]), b = FaceIndex(p[2]), c = FaceIndex(p[3]);
                // mirrored X flips the winding, so swap two corners to keep faces outward
                current.Add(a);
                current.Add(c);
                current.Add(b);
            }
        }

        var chunk = new GameObject(name);
        chunk.transform.SetParent(parent, false);
        chunk.isStatic = true;
        int total = 0;
        foreach (KeyValuePair<string, List<int>> g in groups)
        {
            List<int> src = g.Value;
            if (src.Count == 0 || (skipGround && g.Key == "ground")) continue;
            var remap = new Dictionary<int, int>();
            var verts = new List<Vector3>();
            var uv = new List<Vector2>();
            var tris = new int[src.Count];
            for (int k = 0; k < src.Count; k++)
            {
                int gi = src[k];
                int li;
                if (!remap.TryGetValue(gi, out li))
                {
                    li = verts.Count;
                    remap[gi] = li;
                    verts.Add(positions[gi]);
                    uv.Add(gi < uvs.Count ? uvs[gi] : Vector2.zero);
                }
                tris[k] = li;
            }
            var mesh = new Mesh { name = name + "_" + g.Key };
            if (verts.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            AssetDatabase.CreateAsset(mesh, assetDir + "/Meshes/" + mesh.name + ".asset");

            var go = new GameObject(g.Key);
            go.transform.SetParent(chunk.transform, false);
            go.isStatic = true;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            Material mat;
            if (!materials.TryGetValue(g.Key, out mat)) materials.TryGetValue("ground", out mat);
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            if (!NoCollider.Contains(g.Key)) go.AddComponent<MeshCollider>().sharedMesh = mesh;
            if (groundLayer >= 0 && GroundLike.Contains(g.Key)) go.layer = groundLayer;
            total += tris.Length / 3;
        }
        return total;
    }

    static int FaceIndex(string token)
    {
        int slash = token.IndexOf('/');
        string s = slash >= 0 ? token.Substring(0, slash) : token;
        return int.Parse(s, CultureInfo.InvariantCulture) - 1;
    }
}
#endif
