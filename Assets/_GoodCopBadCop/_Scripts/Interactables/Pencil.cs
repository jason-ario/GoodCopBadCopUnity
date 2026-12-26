using System.Collections.Generic;
using UnityEngine;

public class Pencil : PickableObject
{
    static Mesh shaft;
    static Material lacquer;

    protected override void Awake()
    {
        base.Awake();
        var barrel = transform.Find("mesh_id27");
        var cone = transform.Find("mesh_id29");
        if (!barrel || !cone || !barrel.TryGetComponent<MeshFilter>(out var filter) ||
            !barrel.TryGetComponent<MeshRenderer>(out var renderer) ||
            !cone.TryGetComponent<MeshRenderer>(out var oldTip)) return;

        if (!shaft) shaft = BuildPencil();
        if (!lacquer)
        {
            // Use the game's existing pencil lighting and outline with a strip of swatches.
            Color32[] colors = {
                new(173,33,38,255), new(202,46,39,255), new(122,22,31,255),
                new(219,170,112,255), new(245,204,149,255), new(113,22,27,255),
                new(197,139,66,255), new(249,208,132,255), new(99,61,38,255),
                new(57,42,42,255), new(215,126,109,255)
            };
            var strip = new Texture2D(colors.Length, 1, TextureFormat.RGBA32, false)
                { name = "Pencil finishes", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            strip.SetPixels32(colors);
            strip.Apply(false, true);
            lacquer = new Material(renderer.sharedMaterial) { name = "Inspection pencil" };
            lacquer.mainTexture = strip;
            if (lacquer.HasProperty("_BaseMap")) lacquer.SetTexture("_BaseMap", strip);
        }
        filter.sharedMesh = shaft;
        renderer.sharedMaterial = lacquer;
        oldTip.enabled = false;
    }

    // In the imported barrel's local coordinates. Keep the sharpened point at
    // the original cone's apex for the notebook's two-stroke writing pose.
    static Mesh BuildPencil()
    {
        var vertices = new List<Vector3>();
        var uv = new List<Vector2>();
        var triangles = new List<int>();
        float z = -1.43f, radius = 0;
        void Ring(float end, float size, int color, bool facets = false)
        {
            for (int i = 0; i < 12; i++)
            {
                // Broad flats alternate with narrow bevels.
                Vector3 Direction(int side)
                {
                    float a = (side / 2 * 60 + (side % 2 == 0 ? 3 : 57)) * Mathf.Deg2Rad;
                    return new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0);
                }
                int index = vertices.Count;
                var a = Direction(i);
                var b = Direction(i + 1);
                vertices.Add(radius * a + Vector3.forward * z);
                vertices.Add(radius * b + Vector3.forward * z);
                vertices.Add(size * b + Vector3.forward * end);
                vertices.Add(size * a + Vector3.forward * end);
                int tone = facets && i % 2 == 1 ? color + 1 : color;
                for (int j = 0; j < 4; j++) uv.Add(new Vector2((tone + .5f) / 11f, .5f));
                if (radius > 0) triangles.AddRange(new[]{index,index+1,index+2});
                if (size > 0) triangles.AddRange(new[]{index,index+2,index+3});
            }
            z = end;
            radius = size;
        }
        Ring(-1.43f,.117f,10);
        Ring(-1.40f,.143f,10);
        Ring(-1.28f,.143f,10);
        Ring(-1.27f,.16f,8);
        for (int i = 0; i < 3; i++)
        {
            Ring(z+.017f,.17f,7);
            Ring(z+.037f,.17f,6,true);
            Ring(z+.015f,.16f,8);
        }
        Ring(-1.04f,.158f,9);
        Ring(-.96f,.158f,2);
        Ring(-.94f,.158f,7);
        Ring(-.89f,.158f,2);
        Ring(-.875f,.158f,6);
        Ring(1.40f,.158f,0,true);
        Ring(1.43f,.154f,2);
        Ring(1.83f,.045f,3,true);
        Ring(1.97f,.012f,5);
        Ring(1.98f,0,0);
        var mesh = new Mesh { name = "Red marking pencil" };
        mesh.SetVertices(vertices);
        mesh.SetUVs(0, uv);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();
        return mesh;
    }
}
