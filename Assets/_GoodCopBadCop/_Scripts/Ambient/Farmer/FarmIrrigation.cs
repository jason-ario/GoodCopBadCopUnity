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
        public Transform rabbitRun;
        public GameObject clearStream, dirtyStream;
        public Transform equipmentShelf;
        public PickableItemData counter, pumpkin;
        public ScriptedDialogue inspection, harvest;

        [Header("Farm sounds and well apparition")]
        [SerializeField] AudioClip knock, step, grip, wheel;
        [SerializeField] Material watcherInk;
        [SerializeField] Transform eave;
        RoofWatcherView _visitor;
        Coroutine _watch;
        bool _seen, _rinsed;
        float _flushUntil;

        // Local scares never claim the booth encounter, interrupt input or affect the save.
        public void OnSurveyChanged(FarmSurvey before, FarmSurvey after)
        {
            WatchWell(after);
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

        public void WatchWell(FarmSurvey state)
        {
            if (_seen || _watch != null || !state.Interviewed || state.Samples == 0 || !eave) return;
            _watch = StartCoroutine(WaitForGlance());
        }

        IEnumerator WaitForGlance()
        {
            // Wait for a sightline to the open side of the well. Don't spend the event behind the player.
            var wait = new WaitForSeconds(.15f);
            var lip = eave.position;
            var face = lip + Vector3.down * .91f;
            Camera cam;
            while (true)
            {
                yield return wait;
                cam = Camera.main;
                if (!cam || ScriptedDialogueRunner.IsScriptedModeActive) continue;
                var delta = face - cam.transform.position;
                if (delta.z < -1.1f && delta.sqrMagnitude < 100 &&
                    Vector3.Dot(cam.transform.forward, delta.normalized) > .64f &&
                    !Physics.Linecast(cam.transform.position, face, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    break;
            }
            _seen = true;
            var pane = new Bounds(lip + new Vector3(-.49f, -1, -.34f), new Vector3(2, 2, 0));
            _visitor = new RoofWatcherView(pane, 1, watcherInk, grip, lowEave: true);
            var visit = new RoofVisit { Stage = RoofStage.Crawl };
            float stared = 0;
            for (float age = 0; cam && age < 7 && !ScriptedDialogueRunner.IsScriptedModeActive; age += Time.deltaTime)
            {
                var eye = cam.transform.position;
                if (age >= RoofVisit.DropTime)
                {
                    visit.Stage = RoofStage.Watch;
                    if (Vector3.Dot(cam.transform.forward, (_visitor.Head.position - eye).normalized) > .965f)
                        stared += Time.deltaTime;
                    if (stared > .64f || (eye - face).sqrMagnitude < 2.25f) break;
                }
                _visitor.Pose(visit, age, eye, 1);
                yield return null;
            }
            visit.Stage = RoofStage.Repelled;
            visit.Impact = _visitor.Head.position;
            for (float t = 0; cam && t < RoofVisit.EscapeTime; t += Time.deltaTime)
            {
                _visitor.Pose(visit, t, cam.transform.position, 1);
                yield return null;
            }
            _visitor.Dispose();
            _visitor = null;
            _watch = null;
        }

        void OnDisable() => StopVisit();

        public void StopVisit()
        {
            StopAllCoroutines();
            _visitor?.Dispose();
            _visitor = null;
            _watch = null;
            _seen = false;
        }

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
