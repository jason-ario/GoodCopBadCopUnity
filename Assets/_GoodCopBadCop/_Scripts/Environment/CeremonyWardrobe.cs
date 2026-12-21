using UnityEngine;

namespace GoodCopBadCop.EnvironmentSystem
{
    public sealed class CeremonyWardrobe : ScriptableObject
    {
        [System.Serializable]
        public class Fit
        {
            public SuspectData character;
            public Material scarf;
            public Vector3 scarfSize;
            public Material skirt;
            [Tooltip("Half width at the waist, hips and hem in metres.")]
            public Vector3 skirtWidths;
            public Vector2 waistOffset; // Vertical and forward offsets from the spine, in metres.
        }

        public Mesh kerchief;
        public Fit[] fittings;

        // Called once on each peer when adopting an event actor, including late joins.
        public static void Dress(SuspectCharacter person)
        {
            if (!person || !person.Data || person.Data.Sex != "Female") return;
            var wardrobe = Resources.Load<CeremonyWardrobe>("CeremonyWardrobe");
            if (!wardrobe) return;
            foreach (var fit in wardrobe.fittings)
            {
                if (fit.character != person.Data) continue;
                var rig = person.animator;
                if (!rig || !rig.isHuman) return;

                // Use the authored rest axes even if this peer joined mid-animation.
                var prefab = fit.character.CharacterPrefab;
                var restHead = prefab.animator.GetBoneTransform(HumanBodyBones.Head);
                var head = rig.GetBoneTransform(HumanBodyBones.Head);
                var scarf = new GameObject("Ceremony kerchief") { layer = rig.gameObject.layer };
                scarf.transform.SetParent(head, false);
                scarf.transform.localRotation = Quaternion.Inverse(restHead.rotation) * prefab.transform.rotation;
                scarf.transform.localScale = fit.scarfSize / restHead.lossyScale.x;
                scarf.AddComponent<MeshFilter>().sharedMesh = wardrobe.kerchief;
                scarf.AddComponent<MeshRenderer>().sharedMaterial = fit.scarf;

                if (fit.skirt)
                {
                    var skirt = new GameObject("Ceremony skirt") { layer = rig.gameObject.layer };
                    skirt.transform.SetParent(rig.transform, false);
                    skirt.AddComponent<CeremonySkirt>().FitTo(person, fit);
                }
                return;
            }
        }
    }
}
