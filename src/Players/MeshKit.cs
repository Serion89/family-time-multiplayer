using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace FamilyTimeMP
{
    /// <summary>One horizontal slice of a body part: height, half width, half depth, and how far it is moved to the front.</summary>
    internal struct Ring
    {
        public float Y, X, Z, Front;
        public Ring(float y, float x, float z, float front = 0f) { Y = y; X = x; Z = z; Front = front; }
    }

    /// <summary>
    /// Builds body parts in code, so the mod needs no asset files: closed skins over a stack of rings, with a dark
    /// outline like the characters of the game.
    /// </summary>
    internal sealed class MeshKit
    {
        private const int Segments = 20;
        private const float OutlineWidth = 0.0075f;

        private static readonly int MainTexture = Shader.PropertyToID("_MainTex");
        private static Material _mama;
        private readonly List<Texture2D> _pictures = new List<Texture2D>();
        private readonly List<Material> _materials = new List<Material>();
        private readonly List<Mesh> _meshes = new List<Mesh>();
        private Material _outline;

        /// <summary>
        /// A copy of Wolf Mama's material with another picture, so that our figures get the flat light of the game's
        /// characters. Null when the game has not loaded her yet.
        /// </summary>
        public Material Character(Texture picture)
        {
            if (_mama == null)
            {
                Material[] loaded = Resources.FindObjectsOfTypeAll<Material>();
                for (int i = 0; i < loaded.Length && _mama == null; i++) if (loaded[i].name == "wolf_mama") _mama = loaded[i];
                if (_mama == null) return null;
            }
            Material material = new Material(_mama);
            material.SetTexture(MainTexture, picture);
            _materials.Add(material);
            return material;
        }

        public Material Paint(Color color)
        {
            Texture2D picture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            picture.SetPixels32(new Color32[] { color, color, color, color });
            picture.Apply();
            _pictures.Add(picture);
            Material material = Character(picture);
            if (material != null) return material;
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) return null;
            material = new Material(shader);
            material.SetColor(Shader.PropertyToID("_BaseColor"), color);
            _materials.Add(material);
            return material;
        }

        public static Transform Pivot(Transform parent, float x, float y, float z)
        {
            Transform pivot = new GameObject("Pivot").transform;
            pivot.SetParent(parent, false);
            pivot.localPosition = new Vector3(x, y, z);
            return pivot;
        }

        /// <summary>An ellipsoid.</summary>
        public Transform Ball(Transform parent, Material material, Vector3 position, Vector3 size, Vector3 turn = default(Vector3), bool outline = true)
        {
            Ring[] rings = new Ring[9];
            for (int i = 0; i < rings.Length; i++)
            {
                float angle = 3.14159265f * i / (rings.Length - 1), r = Mathf.Max(0.02f, Mathf.Sin(angle));
                rings[i] = new Ring(-Mathf.Cos(angle) * size.y * 0.5f, r * size.x * 0.5f, r * size.z * 0.5f);
            }
            Transform shape = Skin(parent, material, rings, 2f, outline);
            shape.localPosition = position;
            shape.localRotation = Quaternion.Euler(turn);
            return shape;
        }

        /// <summary>A closed skin over rings from bottom to top. A <paramref name="squareness"/> of 2 is round, 4 is almost a box.</summary>
        public Transform Skin(Transform parent, Material material, Ring[] rings, float squareness = 2f, bool outline = true)
        {
            Vector3[] points;
            int[] triangles;
            Vector3[] normals;
            Build(rings, squareness, out points, out normals, out triangles);
            Transform shape = Render(parent, material, points, normals, triangles, true);
            if (!outline) return shape;
            if (_outline == null) _outline = Paint(new Color(0.07f, 0.05f, 0.05f));
            // The same skin, a little larger and inside out: only its far side is visible, as a line around the shape.
            Vector3[] grown = new Vector3[points.Length], inward = new Vector3[points.Length];
            for (int i = 0; i < points.Length; i++) { grown[i] = points[i] + normals[i] * OutlineWidth; inward[i] = -normals[i]; }
            int[] flipped = new int[triangles.Length];
            for (int i = 0; i < triangles.Length; i += 3) { flipped[i] = triangles[i]; flipped[i + 1] = triangles[i + 2]; flipped[i + 2] = triangles[i + 1]; }
            Render(shape, _outline, grown, inward, flipped, false);
            return shape;
        }

        private static void Build(Ring[] rings, float squareness, out Vector3[] points, out Vector3[] normals, out int[] triangles)
        {
            int columns = Segments + 1, last = rings.Length * columns;
            points = new Vector3[last + 2];
            float power = 2f / squareness;
            for (int r = 0; r < rings.Length; r++)
            {
                for (int s = 0; s <= Segments; s++)
                {
                    float angle = 6.2831853f * s / Segments, cos = Mathf.Cos(angle), sin = Mathf.Sin(angle);
                    points[r * columns + s] = new Vector3(Mathf.Sign(cos) * Mathf.Pow(Mathf.Abs(cos), power) * rings[r].X, rings[r].Y,
                        Mathf.Sign(sin) * Mathf.Pow(Mathf.Abs(sin), power) * rings[r].Z + rings[r].Front);
                }
            }
            Ring bottom = rings[0], top = rings[rings.Length - 1];
            points[last] = new Vector3(0f, bottom.Y, bottom.Front);
            points[last + 1] = new Vector3(0f, top.Y, top.Front);
            triangles = new int[(rings.Length - 1) * Segments * 6 + Segments * 6];
            int t = 0;
            for (int s = 0; s < Segments; s++)
            {
                for (int r = 0; r < rings.Length - 1; r++)
                {
                    int i = r * columns + s, up = i + columns;
                    triangles[t++] = i; triangles[t++] = up; triangles[t++] = i + 1;
                    triangles[t++] = i + 1; triangles[t++] = up; triangles[t++] = up + 1;
                }
                int end = (rings.Length - 1) * columns + s;
                triangles[t++] = last; triangles[t++] = s; triangles[t++] = s + 1;
                triangles[t++] = last + 1; triangles[t++] = end + 1; triangles[t++] = end;
            }
            // The engine's own RecalculateNormals was stripped from the game.
            normals = new Vector3[points.Length];
            for (int i = 0; i < t; i += 3)
            {
                Vector3 n = Vector3.Cross(points[triangles[i + 1]] - points[triangles[i]], points[triangles[i + 2]] - points[triangles[i]]);
                normals[triangles[i]] += n; normals[triangles[i + 1]] += n; normals[triangles[i + 2]] += n;
            }
            for (int r = 0; r < rings.Length; r++)
            {
                // First and last column are the same line.
                Vector3 seam = normals[r * columns] + normals[r * columns + Segments];
                normals[r * columns] = normals[r * columns + Segments] = seam;
            }
            for (int i = 0; i < normals.Length; i++) normals[i] = normals[i].normalized;
        }

        private Transform Render(Transform parent, Material material, Vector3[] points, Vector3[] normals, int[] triangles, bool shadow)
        {
            Mesh mesh = new Mesh { name = "FamilyTimeMP", vertices = points, normals = normals, triangles = triangles };
            mesh.RecalculateBounds();
            _meshes.Add(mesh);
            GameObject shape = new GameObject("Shape");
            shape.transform.SetParent(parent, false);
            shape.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer renderer = shape.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = shadow ? ShadowCastingMode.On : ShadowCastingMode.Off;
            return shape.transform;
        }

        public void Dispose()
        {
            for (int i = 0; i < _materials.Count; i++) Object.Destroy(_materials[i]);
            for (int i = 0; i < _meshes.Count; i++) Object.Destroy(_meshes[i]);
            for (int i = 0; i < _pictures.Count; i++) Object.Destroy(_pictures[i]);
            _materials.Clear();
            _pictures.Clear();
            _meshes.Clear();
        }
    }
}
