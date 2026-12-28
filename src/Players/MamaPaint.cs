using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace FamilyTimeMP
{
    /// <summary>
    /// Gives another player's Wolf Mama a tail and ears in the color of that player. The picture is copied
    /// from the game at run time, once per player, and the game's own one stays as it is.
    /// </summary>
    internal sealed class MamaPaint
    {
        private const string Fur = "wolfmama_Albedo";

        private readonly List<Material> _materials = new List<Material>();
        private Texture2D _picture;
        private RenderTexture _copy;
        private bool _gone;

        public MamaPaint(GameObject mama, Color color)
        {
            Texture picture = null;
            Renderer[] renderers = mama.GetComponentsInChildren<Renderer>(true);
            for (int r = 0; r < renderers.Length; r++)
            {
                if (!HasFur(renderers[r].sharedMaterials)) continue;
                Material[] own = renderers[r].materials; // Unity makes copies for this renderer
                _materials.AddRange(own);
                for (int i = 0; i < own.Length; i++) if (IsFur(own[i])) picture = own[i].GetTexture("_MainTex");
            }
            if (picture != null) Read(picture, color);
            else Log.Warn("Wolf Mama's fur was not found, so she keeps her color.");
        }

        private static bool IsFur(Material material)
        {
            Texture picture = material == null || !material.HasProperty("_MainTex") ? null : material.GetTexture("_MainTex");
            return picture != null && picture.name == Fur;
        }

        private static bool HasFur(Material[] materials)
        {
            for (int i = 0; i < materials.Length; i++) if (IsFur(materials[i])) return true;
            return false;
        }

        // The game's picture is compressed and only on the graphics card.
        private void Read(Texture picture, Color color)
        {
            int width = picture.width, height = picture.height;
            _copy = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Graphics.Blit(picture, _copy);
            AsyncGPUReadback.Request(_copy, 0, TextureFormat.RGBA32, delegate (AsyncGPUReadbackRequest request)
            {
                if (_copy != null) RenderTexture.ReleaseTemporary(_copy);
                _copy = null;
                if (_gone) return;
                if (request.hasError)
                {
                    Log.Warn("Wolf Mama's picture could not be read, so she keeps her color.");
                    return;
                }
                NativeArray<Color32> data = request.GetData<Color32>();
                Color32[] pixels = data.ToArray();
                FurColor.Apply(pixels, width, height, color);
                _picture = new Texture2D(width, height, TextureFormat.RGBA32, true);
                _picture.wrapMode = picture.wrapMode;
                _picture.filterMode = picture.filterMode;
                _picture.anisoLevel = picture.anisoLevel;
                _picture.SetPixels32(pixels);
                _picture.Apply(true, true);
                for (int i = 0; i < _materials.Count; i++) if (IsFur(_materials[i])) _materials[i].SetTexture("_MainTex", _picture);
            });
        }

        public void Dispose()
        {
            _gone = true;
            for (int i = 0; i < _materials.Count; i++) if (_materials[i] != null) Object.Destroy(_materials[i]);
            _materials.Clear();
            if (_picture != null) Object.Destroy(_picture);
            _picture = null;
        }
    }

    /// <summary>Which part of Wolf Mama's picture gets the color of her player. Needs no running game.</summary>
    internal static class FurColor
    {
        // Her tail and her ears share this patch of the picture, in parts of its size. Hair and body have others.
        private const float Left = 0.375f, Right = 0.492f, Bottom = 0.117f, Top = 0.25f;

        /// <summary>Row 0 is the bottom.</summary>
        public static void Apply(Color32[] pixels, int width, int height, Color color)
        {
            for (int y = Mathf.CeilToInt(Bottom * height); y < Top * height; y++)
            {
                for (int x = Mathf.CeilToInt(Left * width); x < Right * width; x++)
                {
                    Color32 p = pixels[y * width + x];
                    int high = Mathf.Max(p.r, Mathf.Max(p.g, p.b)), low = Mathf.Min(p.r, Mathf.Min(p.g, p.b));
                    if (high > 130 || high - low > 24) continue; // skin and blush
                    float light = 0.6f + high / 255f * 1.4f;     // keeps lighter spots lighter
                    pixels[y * width + x] = new Color32(Channel(color.r * light), Channel(color.g * light), Channel(color.b * light), p.a);
                }
            }
        }

        private static byte Channel(float value) { return (byte)(Mathf.Clamp01(value) * 255f); }
    }
}
