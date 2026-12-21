using UnityEngine;

namespace GoodCopBadCop.EnvironmentSystem
{
    // Follow the two animated legs with a single continuous pleated surface.
    public sealed class CeremonySkirt : MonoBehaviour
    {
        private const int Sides = 48;
        private const int Rows = 12;
        private readonly Vector3[] vertices = new Vector3[(Sides + 1) * (Rows + 1)];
        private Transform root, waist, hips, leftKnee, rightKnee, leftFoot, rightFoot;
        private Vector3 widths;
        private Vector3 waistOffset;
        private Mesh mesh;

        public void FitTo(SuspectCharacter person, CeremonyWardrobe.Fit fit)
        {
            root = person.transform;
            widths = fit.skirtWidths / fit.character.CharacterPrefab.transform.lossyScale.x;
            waistOffset = new Vector3(0, fit.waistOffset.x, fit.waistOffset.y) / fit.character.CharacterPrefab.transform.lossyScale.x;
            var rig = person.animator;
            waist = rig.GetBoneTransform(HumanBodyBones.Spine);
            hips = rig.GetBoneTransform(HumanBodyBones.Hips);
            leftKnee = rig.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
            rightKnee = rig.GetBoneTransform(HumanBodyBones.RightLowerLeg);
            leftFoot = rig.GetBoneTransform(HumanBodyBones.LeftFoot);
            rightFoot = rig.GetBoneTransform(HumanBodyBones.RightFoot);

            mesh = new Mesh { name = "Pleated wrap skirt" };
            mesh.MarkDynamic();
            var uv = new Vector2[vertices.Length];
            var triangles = new int[Rows * Sides * 6];
            int index = 0;
            for (int row = 0; row <= Rows; row++)
            for (int side = 0; side <= Sides; side++)
            {
                int i = row * (Sides + 1) + side;
                uv[i] = new Vector2(2f * side / Sides, 1f - (float)row / Rows);
                if (row == Rows || side == Sides) continue;
                int next = i + Sides + 1;
                triangles[index++] = i;
                triangles[index++] = next;
                triangles[index++] = i + 1;
                triangles[index++] = i + 1;
                triangles[index++] = next;
                triangles[index++] = next + 1;
            }
            mesh.vertices = vertices;
            mesh.uv = uv;
            mesh.triangles = triangles;
            gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            gameObject.AddComponent<MeshRenderer>().sharedMaterial = fit.skirt;
            LateUpdate();
        }

        private void LateUpdate()
        {
            var toRoot = root.worldToLocalMatrix;
            var toMesh = transform.worldToLocalMatrix * root.localToWorldMatrix;
            var top = toRoot.MultiplyPoint3x4(waist.position) + waistOffset;
            var hip = toRoot.MultiplyPoint3x4(hips.position);
            var lk = toRoot.MultiplyPoint3x4(leftKnee.position);
            var rk = toRoot.MultiplyPoint3x4(rightKnee.position);
            var lf = toRoot.MultiplyPoint3x4(leftFoot.position);
            var rf = toRoot.MultiplyPoint3x4(rightFoot.position);
            float hem = Mathf.Min(lf.y, rf.y);
            for (int row = 0; row <= Rows; row++)
            {
                float t = (float)row / Rows;
                float y = Mathf.Lerp(top.y, hem, t);
                float belt = Mathf.InverseLerp(top.y, hip.y - .04f, y);
                var left = LegAt(y, hip, lk, lf);
                var right = LegAt(y, hip, rk, rf);
                var center = Vector3.Lerp(top, (left + right) * .5f, belt);
                center.y = y;
                float width = Mathf.Lerp(widths.x, widths.y, belt) + (widths.z - widths.y) * t;
                float depth = Mathf.Max(width * .85f, Mathf.Abs(left.z - right.z) * .55f + .22f * belt);
                width = Mathf.Max(width, Mathf.Abs(left.x - right.x) * .5f + .15f);
                for (int side = 0; side <= Sides; side++)
                {
                    float angle = 2 * Mathf.PI * side / Sides;
                    float fold = 1 + (.012f + .045f * t) * Mathf.Cos(12 * angle + t);
                    var offset = new Vector3(width * Mathf.Sin(angle), 0, depth * Mathf.Cos(angle));
                    vertices[row * (Sides + 1) + side] = toMesh.MultiplyPoint3x4(center + offset * fold);
                }
            }
            mesh.vertices = vertices;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
        }

        private static Vector3 LegAt(float y, Vector3 hip, Vector3 knee, Vector3 foot) =>
            y > knee.y ? Vector3.Lerp(hip, knee, Mathf.InverseLerp(hip.y, knee.y, y))
                       : Vector3.Lerp(knee, foot, Mathf.InverseLerp(knee.y, foot.y, y));

        private void OnDestroy()
        {
            if (Application.isPlaying) Destroy(mesh);
            else DestroyImmediate(mesh);
        }
    }
}
