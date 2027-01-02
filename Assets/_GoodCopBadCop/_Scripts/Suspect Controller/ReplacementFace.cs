using UnityEngine;

namespace GoodCopBadCop.Residents
{
    /// <summary>Paint the existing UVs once per spawn. The normal character shader still handles lighting, fog and symptoms.</summary>
    public static class ReplacementFace
    {
        // Landmarks on a 256-square view of each albedo, measured from the top left.
        // The vector between eyes sets rotation and scale even for sideways and inverted UV islands.
        private readonly struct Layout
        {
            public readonly Vector4 Eyes;
            public readonly Vector2 Mouth;
            public readonly string MaterialName;

            public Layout(float x, float y, float u, float v, float mx, float my, string material = "head")
            {
                Eyes = new Vector4(x, y, u, v);
                Mouth = new Vector2(mx, my);
                MaterialName = material;
            }
        }

        private static Layout GetLayout(string resident) => resident switch
        {
            "Vlad" => new Layout(91, 176, 119, 175, 106, 202),
            "Dionise" => new Layout(191, 199, 191, 165, 212, 182, "Face"),
            "Emzar" => new Layout(172, 112, 207, 113, 190, 135),
            "Guram" => new Layout(181, 205, 183, 174, 202, 190),
            "Gvantsa" => new Layout(104, 47, 136, 47, 120, 67, "Head"),
            "Ia" => new Layout(55, 177, 89, 177, 72, 194),
            "Irina" => new Layout(194, 130, 226, 126, 212, 146),
            "Ivan" => new Layout(56, 151, 43, 115, 78, 124),
            "Ksenia" => new Layout(48, 116, 20, 104, 41, 90),
            "Lasha" => new Layout(213, 162, 214, 197, 188, 179),
            "Luka" => new Layout(189, 159, 219, 169, 197, 183),
            "Diko" => new Layout(59, 158, 59, 198, 33, 178),
            "Murat" => new Layout(165, 164, 199, 149, 194, 185),
            "Mzia" => new Layout(80, 58, 104, 30, 116, 65, "face"),
            "Nini" => new Layout(177, 105, 214, 113, 190, 132, "face"),
            "Noe" => new Layout(154, 51, 201, 55, 175, 84, "face"),
            "Nona" => new Layout(188, 205, 196, 168, 220, 192, "face"),
            "Sandro" => new Layout(47, 184, 81, 184, 64, 209, "Head normal"),
            "Temuri" => new Layout(103, 80, 134, 80, 119, 103),
            "Bidzina Chkonia" => new Layout(115, 51, 145, 50, 130, 80, "Head"),
            "Shota Eradze" => new Layout(65, 101, 90, 101, 78, 125),
            "Tina" => new Layout(33, 171, 125, 171, 11, 216, "mask_smiling"),
            "Jana" => new Layout(65, 105, 102, 105, 83, 126),
            "Shorena" => new Layout(78, 119, 76, 165, 52, 142),
            "Chichiko" => new Layout(181, 163, 211, 163, 196, 181, "head.001"),
            "Mariam" => new Layout(155, 176, 155, 208, 179, 193),
            "Petre" => new Layout(154, 194, 154, 164, 173, 179, "Head"),
            "Elizabeth Holmes" => new Layout(42, 102, 38, 87, 31, 97, "lizzie holmes body"),
            "Rumpelt" => new Layout(27, 94, 27, 71, 42, 82, "base rumpelt"),
            _ => default
        };

        // The caller owns the returned texture for the lifetime of the spawned character.
        public static RenderTexture Apply(string resident, GameObject model, int generation)
        {
            if (generation <= 0) return null;
            if (resident == "Butcher")
            {
                FitBandages(model, generation);
                return null;
            }
            Layout layout = GetLayout(resident);
            if (layout.MaterialName == null) return null;
            RenderTexture result = null;
            var block = new MaterialPropertyBlock();
            foreach (var renderer in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var materials = renderer.sharedMaterials;
                for (int i = 0; i < materials.Length; i++)
                {
                    var mat = materials[i];
                    if (!mat || !mat.mainTexture || mat.name.Replace(" (Instance)", "") != layout.MaterialName) continue;
                    if (!result) result = Paint(mat.mainTexture, layout, generation, resident);
                    if (materials.Length == 1) renderer.GetPropertyBlock(block);
                    else renderer.GetPropertyBlock(block, i);
                    block.SetTexture("_BaseMap", result);
                    block.SetTexture("_MainTex", result);
                    if (materials.Length == 1) renderer.SetPropertyBlock(block);
                    else renderer.SetPropertyBlock(block, i);
                }
            }
            return result;
        }

        // The Butcher has no painted face under the wraps. His exposed grin is modeled teeth.
        private static void FitBandages(GameObject model, int generation)
        {
            var head = System.Array.Find(model.GetComponentsInChildren<Transform>(true),
                t => t.name == "mixamorig:Head");
            if (!head || head.Find("Replacement eyes")) return;

            var wraps = System.Array.Find(model.GetComponentsInChildren<SkinnedMeshRenderer>(true),
                r => r.name == "Plane");
            if (!wraps) return;
            var root = new GameObject("Replacement eyes").transform;
            root.SetParent(head, false);
            root.localScale = Vector3.one * .01f; // This skeleton is authored in centimetres.
            float diameter = .098f + .007f * Mathf.Clamp(generation - 1, 0, 2);
            foreach (int side in new[] { -1, 1 })
            {
                var socket = new Vector3(.063f * side, .164f, .145f);
                AddSphere("Socket", socket, new Vector3(diameter, diameter, .054f), Texture2D.blackTexture);
                AddSphere("Pupil", socket + Vector3.forward * .027f, Vector3.one * .013f, Texture2D.whiteTexture);
            }

            void AddSphere(string name, Vector3 position, Vector3 scale, Texture texture)
            {
                var obj = new GameObject(name) { layer = wraps.gameObject.layer };
                obj.transform.SetParent(root, false);
                obj.transform.localPosition = position;
                obj.transform.localScale = scale * .5f; // Built-in sphere has unit radius.
                obj.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Sphere.fbx");
                var renderer = obj.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = wraps.sharedMaterial;
                var block = new MaterialPropertyBlock();
                block.SetTexture("_BaseMap", texture);
                block.SetTexture("_MainTex", texture);
                renderer.SetPropertyBlock(block);
            }
        }

        private static RenderTexture Paint(Texture source, Layout layout, int generation, string resident)
        {
            var paint = new Material(Resources.Load<Shader>("ReplacementFace"));
            paint.SetVector("_Eyes", layout.Eyes);
            paint.SetVector("_Mouth", layout.Mouth);
            paint.SetFloat("_Stage", Mathf.Clamp(generation - 1, 0, 2));
            paint.SetFloat("_SplitMask", resident == "Tina" ? 1 : 0);
            paint.SetFloat("_EyesOnly", resident == "Vlad" ? 1 : 0);
            // Detached eye islands on the miner and Shorena.
            if (resident == "Diko") paint.SetVector("_Detached", new Vector4(216, 168, 229, 197));
            if (resident == "Shorena") paint.SetVector("_Detached", new Vector4(231, 218, 230, 250));
            paint.SetFloat("_Grin", resident switch
            {
                "Temuri" or "Petre" or "Mariam" => .74f,
                "Guram" or "Bidzina Chkonia" or "Nini" => .85f,
                "Ivan" or "Dionise" => 1.08f,
                _ => 1f
            });
            var target = new RenderTexture(source.width, source.height, 0)
            {
                name = "Replacement " + source.name, useMipMap = true, wrapMode = source.wrapMode
            };
            var previous = RenderTexture.active;
            Graphics.Blit(source, target, paint);
            RenderTexture.active = previous;
            if (Application.isPlaying) Object.Destroy(paint);
            else Object.DestroyImmediate(paint);
            return target;
        }
    }
}
