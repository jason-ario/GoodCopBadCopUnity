using System.Collections;
using GoodCopBadCop.Enemies;
using UnityEngine;

namespace GoodCopBadCop.Ambient
{
    // Scene placement and scanner footprints are authored together in farm coordinates.
    public sealed class FarmIrrigation : MonoBehaviour
    {
        public Bounds house, trough, garden, well, tank, outlet;
        public FarmValve[] valves;
        public RabbitMonster rabbit;
        public MutantEnemy roach;
        public Transform rabbitRun;
        public GameObject clearStream, dirtyStream;
        public Transform equipmentShelf;
        public PickableItemData counter, pumpkin, shovel;
        public FarmNest[] nests;
        public ScriptedDialogue inspection, harvest;

        [Header("Farm sounds")]
        [SerializeField] AudioClip knock, step, wheel;
        bool _rinsed;
        float _flushUntil;

        public void OnSurveyChanged(FarmSurvey before, FarmSurvey after)
        {
            foreach (var valve in valves)
                if (before.IsOpen(valve.tap) != after.IsOpen(valve.tap))
                    SFXController.Instance?.PlayAtPosition(wheel, valve.transform.position, .38f, 1f, 9f);

            if (before.Samples == after.Samples || !before.Interviewed) return;
            if (!before.Sampled(FarmSite.House) && after.Sampled(FarmSite.House))
                StartCoroutine(Disturbance(house, true));
            if (!before.Sampled(FarmSite.Trough) && after.Sampled(FarmSite.Trough))
                StartCoroutine(Disturbance(trough, false));
        }

        IEnumerator Disturbance(Bounds site, bool porch)
        {
            var player = PlayerInstance.Instance;
            if (!player || site.SqrDistance(transform.InverseTransformPoint(player.transform.position)) > 25) yield break;
            var feet = player.transform.position;
            yield return new WaitForSeconds(1.1f);
            if (!player || ScriptedDialogueRunner.IsScriptedModeActive) yield break;
            if (porch)
            {
                var wall = transform.TransformPoint(new Vector3(
                    Mathf.Clamp(transform.InverseTransformPoint(feet).x, house.min.x, house.max.x), 3, -12.5f));
                SFXController.Instance?.PlayAtPosition(knock, wall, .82f, .74f, 16, 3);
                yield break;
            }

            // The steps approach from the fence, then stop short of the listener.
            var fence = transform.TransformPoint(trough.center + new Vector3(-4, -.9f, -2));
            for (int i = 0; i < 4 && !ScriptedDialogueRunner.IsScriptedModeActive; i++)
            {
                var pos = Vector3.Lerp(fence, feet, .21f * i);
                SFXController.Instance?.PlayAtPosition(step, pos, .48f + i * .1f, .77f + .06f * (i % 2), 11, 2);
                yield return new WaitForSeconds(.47f - i * .056f);
            }
        }

        void OnDisable() => StopVisit();

        public void StopVisit() => StopAllCoroutines();

        public FarmSite SiteAt(Vector3 hit)
        {
            Vector3 point = transform.InverseTransformPoint(hit);
            if (well.Contains(point)) return FarmSite.Well;
            if (tank.Contains(point)) return FarmSite.Tank;
            if (trough.Contains(point)) return FarmSite.Trough;
            if (garden.Contains(point)) return FarmSite.Garden;
            if (outlet.Contains(point))
            {
                if (point.x > .55f) return FarmSite.Well;
                if (point.x < -.55f) return FarmSite.Tank;
                return FarmSite.Outlet;
            }
            return house.Contains(point) ? FarmSite.House : FarmSite.None;
        }

        public void Show(FarmSurvey state, bool animate)
        {
            foreach (var valve in valves) valve.Show(state.IsOpen(valve.tap), animate);
            bool draining = state.DrainOpen && (!state.WellClosed || state.TankOpen);
            if (animate && draining && state.Rinsed && !_rinsed) _flushUntil = Time.time + .85f;
            _rinsed = state.Rinsed;
            CancelInvoke(nameof(RunClear));
            bool flushing = animate && draining && _rinsed && _flushUntil > Time.time;
            dirtyStream.SetActive(draining && (!_rinsed || flushing));
            clearStream.SetActive(draining && _rinsed && !flushing);
            if (flushing) Invoke(nameof(RunClear), _flushUntil - Time.time);
        }

        void RunClear()
        {
            dirtyStream.SetActive(false);
            clearStream.SetActive(true);
        }

        public bool NearTap(FarmTap tap, Vector3 position)
        {
            foreach (var valve in valves)
                if (valve.tap == tap && Vector3.Distance(valve.transform.position, position) < 4f)
                    return true;
            return false;
        }
    }
}
