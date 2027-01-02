using GoodCopBadCop.Broadcast;
using GoodCopBadCop.Enemies;
using GoodCopBadCop.EnvironmentSystem;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace GoodCopBadCop.Tests.Editor
{
    public class RadioStationTests
    {
        [Test]
        public void BothPanelsPrecedeTheReturnAndOnlyDefeatCompletesTheVisit()
        {
            var state = new RadioState { Phase = RadioPhase.Tuning };
            state.StartStruggle(2);
            Assert.False(state.Fighting);
            state.Phase = RadioPhase.Tower;
            state.LockRelay();
            Assert.AreEqual(RadioPhase.ReturnToStudio, state.Phase);
            Assert.True(state.Tuned);
            Assert.False(state.Investigated);
            state.StartStruggle(10);
            Assert.True(state.Fighting);
            Assert.AreNotEqual(0f, state.Rock(11));
            for (int i = 0; i < 120; ++i)
                Assert.LessOrEqual(Mathf.Abs(state.Rock(10 + i / 30d)), 1.81f);
            Assert.False(state.CanOverload(11));
            state.Released = true;
            Assert.AreEqual(0f, state.Rock(15));
            Assert.False(state.CanOverload(15));
            state.BrokenProps |= 1 << (int)RadioStudio.Prop.Desk;
            Assert.True(state.CanOverload(15));
            state.OverloadAt = 15;
            Assert.False(state.CanOverload(28.99));
            Assert.True(state.CanOverload(29));
            state.LoseOperator();
            Assert.True(state.Investigated && state.Dead);
            Assert.AreEqual(RadioPhase.Visited, state.Phase);
            Assert.False(state.CanOverload(30));
        }

        [Test]
        public void OldSaveWithDeadOperatorDoesNotRequireAReturn()
        {
            var state = RadioState.Load(new SaveSlot { RadioOperatorDead = true });
            state.Phase = RadioPhase.Tower;
            state.LockRelay();
            Assert.True(state.Investigated);
            Assert.AreEqual(RadioPhase.Visited, state.Phase);
        }

        [Test]
        public void OperatorUsesHumanoidAttacksAndScalesWithTeam()
        {
            var kit = Resources.Load<OperatorKit>("OperatorKit");
            Assert.IsTrue(kit.Growth && kit.Cable && kit.Snap && kit.Feedback && kit.Creak && kit.Viscera && kit.Tissue);
            foreach (var attack in new[] { kit.Shoulder, kit.Sweep, kit.Grab })
            {
                Assert.True(attack["Dog Jump"].humanMotion);
                Assert.AreEqual("Operator Stalk", attack["Dog Walk"].name);
                Assert.AreSame(attack["Dog Walk"], attack["Dog Run"]);
                Assert.True(attack["Dog Walk"].isLooping);
            }
            Assert.AreEqual("Operator Breakout", kit.Shoulder["Ocho Attack"].name);
            Assert.AreEqual("Operator Lash", kit.Sweep["Dog Jump"].name);
            Assert.True(kit.Lash && kit.Smash && kit.Glass);
            Assert.Greater(OperatorKit.Health(2), OperatorKit.Health(1));
        }

        [Test]
        public void OperatorPlantsAndLashesDownTheLockedHeading()
        {
            for (int i = 0; i < 6; ++i)
            {
                Assert.AreNotEqual(FullMutantStyle.WhipSpin, OperatorKit.Move(i));
                Assert.AreEqual(FullMutantStyle.OperatorLash, OperatorKit.Move(i, true));
            }
            var attack = new FullMutantAttack(FullMutantStyle.OperatorLash);
            Assert.True(attack.BrakesForStrike && attack.Sweeps && !attack.Spins);
            Assert.AreEqual(attack.Duration, Resources.Load<OperatorKit>("OperatorKit").Sweep["Dog Jump"].length, .001f);
            Assert.GreaterOrEqual(attack.ContactTime - attack.LockTime, .38f);
            Assert.GreaterOrEqual(attack.Range, 5.5f);
            Assert.Greater(attack.SweepPosition(attack.SweepEnd).z, attack.Range);
            Assert.AreEqual(attack.SweepEnd, attack.ExtensionEnd(0));
            Assert.AreEqual(.95f, attack.ExtensionEnd(.95f));
            Assert.Less(attack.SweepPosition(attack.ExtensionEnd(.95f)).z, 2.5f);
            float previous = 0f;
            for (float t = attack.ContactTime; t < attack.SweepEnd; t += 1 / 120f)
            {
                Vector3 sample = attack.SweepPosition(t);
                Assert.Greater(sample.z, previous);
                Assert.Less(Mathf.Abs(sample.x) + attack.HalfWidth, 1);
                previous = sample.z;
            }
        }

        [Test]
        public void BrokenStudioFurniturePersistsAcrossDayChanges()
        {
            var slot = new SaveSlot();
            Assert.AreEqual(0, RadioState.Load(slot).BrokenProps);
            int mask = (1 << (int)RadioStudio.Prop.Desk) | (1 << (int)RadioStudio.Prop.Glass)
                     | (1 << (int)RadioStudio.Prop.OfficeChair);
            var state = new RadioState { Phase = RadioPhase.Operator, BrokenProps = mask };
            state.LoseOperator();
            state.Save(slot);
            var loaded = RadioState.Load(slot);
            Assert.AreEqual(mask, loaded.BrokenProps);
            Assert.Zero(loaded.ImpactAt);
        }

        [Test]
        public void StudioBreakablesCoverFurnitureAndKeepMissionEquipment()
        {
            var studio = Resources.Load<RadioStudio>("DistrictRadio");
            var property = new UnityEditor.SerializedObject(studio).FindProperty("_furniture");
            var ids = new System.Collections.Generic.HashSet<int>();
            var parts = new System.Collections.Generic.HashSet<GameObject>();
            for (int i = 0; i < property.arraySize; ++i)
            {
                var group = property.GetArrayElementAtIndex(i);
                Assert.True(ids.Add(group.FindPropertyRelative("Id").intValue));
                Assert.True(group.FindPropertyRelative("Surface").objectReferenceValue);
                var roots = group.FindPropertyRelative("Parts");
                Assert.Greater(roots.arraySize, 0);
                for (int j = 0; j < roots.arraySize; ++j)
                {
                    var part = (GameObject)roots.GetArrayElementAtIndex(j).objectReferenceValue;
                    Assert.True(part && parts.Add(part));
                    Assert.False(studio.Seat.IsChildOf(part.transform) || studio.Switch.IsChildOf(part.transform)
                        || studio.Bay.transform.IsChildOf(part.transform), part.name);
                    if (part.GetComponent<Collider>())
                    {
                        var modifier = part.GetComponent<Unity.AI.Navigation.NavMeshModifier>();
                        Assert.True(modifier && modifier.ignoreFromBuild, part.name);
                    }
                }
            }
            Assert.AreEqual(System.Enum.GetValues(typeof(RadioStudio.Prop)).Length, ids.Count);
            foreach (var name in new[] { "Desk front", "Observation glass", "News desk", "Old_chair01",
                       "Office Chair", "Station joinery/Announcer console", "Fan", "Fan spindle" })
                Assert.True(parts.Contains(studio.transform.Find(name).gameObject), name);
        }

        [Test]
        public void FanCrossesObservationGlassAtTheBreakFrame()
        {
            var studio = Resources.Load<RadioStudio>("DistrictRadio");
            var collapse = (AnimationClip)new UnityEditor.SerializedObject(studio)
                .FindProperty("_collapse").objectReferenceValue;
            var wreckage = Object.Instantiate(studio.transform.Find("Desk collapse").gameObject);
            try
            {
                var pane = studio.transform.Find("Observation glass");
                float glass = studio.Seat.InverseTransformPoint(pane.position).z;
                var fan = wreckage.transform.Find("Falling fan");
                collapse.SampleAnimation(wreckage, 0);
                Assert.Less(fan.localPosition.z, 2f);
                collapse.SampleAnimation(wreckage, RadioState.FanFlight);
                Assert.AreEqual(glass, fan.localPosition.z, .25f);
                Assert.That(fan.localPosition.y, Is.InRange(1.8f, 3.6f));
                collapse.SampleAnimation(wreckage, collapse.length);
                Assert.Greater(fan.localPosition.z, glass);
                Assert.Less(fan.localPosition.y, .6f);
            }
            finally { Object.DestroyImmediate(wreckage); }
        }

        [Test]
        public void OperatorMutationUsesTexturedCharacterShadingInTheDarkStudio()
        {
            var attendant = Resources.Load<RadioStudio>("DistrictRadio").OperatorPrefab;
            var uniform = attendant.GetComponentInChildren<SkinnedMeshRenderer>().sharedMaterial;
            var kit = Resources.Load<OperatorKit>("OperatorKit");
            Assert.AreEqual(uniform.shader, kit.Tissue.shader);
            Assert.AreNotEqual(uniform.mainTexture, kit.Tissue.mainTexture);
            foreach (var material in new[] { uniform, kit.Tissue })
            {
                Assert.IsNotNull(material.mainTexture, material.name);
                Assert.AreEqual(FilterMode.Point, material.mainTexture.filterMode, material.name);
                Assert.IsTrue(material.IsKeywordEnabled("TCP2_SKETCH"), material.name);
                Assert.IsNotNull(material.GetTexture("_SketchTexture"), material.name);
                // The hallway has almost no ambient light. A black shadow tint loses the silhouette.
                Assert.Greater(material.GetColor("_SColor").grayscale, 0f, material.name);
            }

            foreach (string part in new[] { "Mantle", "Lash", "Sickle", "Cilia" })
            {
                var mesh = kit.Viscera.transform.Find(part).GetComponent<MeshFilter>().sharedMesh;
                Assert.IsTrue(mesh.isReadable, part);
                Assert.AreEqual(mesh.vertexCount, mesh.uv.Length, part);
            }
        }

        [Test]
        public void WatcherLocksTheBitePointAndAllowsADodge()
        {
            var visit = new TowerVisit { Start = 10, Noticed = 13, Aim = Vector3.up * 1.45f };
            Assert.Less(visit.SinceBite(15.4), 0);
            Assert.Greater(visit.SinceBite(16), 0);
            Assert.True(visit.InReach(Vector3.zero));
            Assert.False(visit.InReach(Vector3.right * 1.5f));
            Assert.False(visit.Finished(19));
            Assert.True(visit.Finished(22));
        }

        [Test]
        public void PatchBayRequiresTheWholeSignalChain()
        {
            var off = new RadioState { Phase = RadioPhase.Breaker };
            Assert.False(off.TryPatch(0, 1));
            Assert.False(off.NeedsTuning);
            var state = new RadioState { Phase = RadioPhase.Patching };
            Assert.IsFalse(state.TryPatch(-1, 0));
            Assert.IsFalse(state.TryPatch(0, 3));
            Assert.IsTrue(state.TryPatch(0, 0));
            Assert.IsFalse(state.TryPatch(2, 0));
            Assert.IsTrue(state.TryPatch(0, -1));
            Assert.IsTrue(state.TryPatch(2, 0));
            Assert.IsTrue(state.TryPatch(1, 2));
            Assert.IsFalse(state.NeedsTuning);
            Assert.IsTrue(state.TryPatch(0, 1));
            Assert.IsTrue(state.Patched);
            Assert.AreEqual(RadioPhase.Tuning, state.Phase);
            Assert.IsFalse(state.TryPatch(1, -1));
        }

        [Test]
        public void PatchBayHasThreePhysicalLeads()
        {
            var studio = Resources.Load<RadioStudio>("DistrictRadio");
            Assert.IsNotNull(studio.Bay.GetComponent<Collider>());
            Assert.IsNotNull(studio.Bay.GetComponent<RadioTuner>());
            Assert.AreEqual(3, studio.Bay.Inputs.Length);
            Assert.AreEqual(3, studio.Bay.Plugs.Distinct().Count());
            Assert.IsTrue(studio.Bay.Leads.All(lead => lead.sharedMesh.vertexCount > 100));
        }

        [Test]
        public void BoothRepeatsBeforeMissionAndFallsSilentPermanentlyAfterDeath()
        {
            var state = RadioState.Load(JsonUtility.FromJson<SaveSlot>("{}"));
            Assert.IsTrue(state.Audible && state.Repeating);
            state.Phase = RadioPhase.Tower;
            state.LockRelay();
            Assert.True(state.Repeating);
            state.StartStruggle(10);
            Assert.True(state.Repeating);
            state.Released = true;
            Assert.False(state.Audible);
            state.LoseOperator();
            var slot = new SaveSlot();
            state.Save(slot);
            var restored = RadioState.Load(JsonUtility.FromJson<SaveSlot>(JsonUtility.ToJson(slot)));
            Assert.IsFalse(restored.Audible || restored.Repeating);
        }

        [Test]
        public void StationRequiresItsOwnKeyAndRemembersTheUnlock()
        {
            var slot = new SaveSlot { UnlockedLockIds = new[] { "OtherGate" } };
            Assert.IsFalse(RadioState.Load(slot).GateUnlocked);
            slot.UnlockedLockIds = new[] { RadioStudio.GateLockId };
            Assert.IsTrue(RadioState.Load(JsonUtility.FromJson<SaveSlot>(JsonUtility.ToJson(slot))).GateUnlocked);
            Assert.IsTrue(RadioState.Load(new SaveSlot { RadioStationInvestigated = true }).GateUnlocked);
        }

        [Test]
        public void StationGateHasMatchingPickupAndPhysicalBarrier()
        {
            var studio = Resources.Load<RadioStudio>("DistrictRadio");
            Assert.IsNotNull(studio.GateKey.PickUpPrefab.GetComponent<KeyController>());
            var gate = studio.Gate;
            Assert.IsNotNull(gate);
            Assert.AreEqual(1, studio.GetComponentsInChildren<GateController>(true).Length);
            Assert.IsTrue(gate.gameObject.activeSelf);
            Assert.IsNotNull(gate.Padlock);
            Assert.AreSame(gate, gate.Padlock.LockableTarget);
            Assert.AreEqual(RadioStudio.GateLockId, gate.Padlock.LockId);
            Assert.AreSame(studio.PadlockMount, gate.Padlock.transform.parent);
            AssertSharedEntrancePart(gate, "Assets/_GoodCopBadCop/_Prefabs/Environment/Decor/Gate.prefab");
            AssertSharedEntrancePart(gate.Padlock, "Assets/_GoodCopBadCop/_Prefabs/Lock.prefab");
            Assert.IsTrue(gate.GetComponentsInChildren<MeshRenderer>().Any(renderer => renderer.enabled));
            Assert.IsTrue(gate.GetComponentsInChildren<Collider>().Any(c => c.enabled && !c.isTrigger));
            Assert.AreEqual(studio.YardOriginals.Length, studio.YardSketch.Length);
        }

        private static void AssertSharedEntrancePart(Component part, string path)
        {
            var original = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.AreSame(original, UnityEditor.PrefabUtility.GetCorrespondingObjectFromSource(part.gameObject));
            CollectionAssert.AreEqual(
                original.GetComponentsInChildren<MeshRenderer>(true).SelectMany(x => x.sharedMaterials),
                part.GetComponentsInChildren<MeshRenderer>(true).SelectMany(x => x.sharedMaterials));
        }

        [Test]
        public void StationEntranceLeavesRoomBeyondTheGate()
        {
            var studio = Resources.Load<RadioStudio>("DistrictRadio");
            var entrance = studio.transform.Find("Entry beam");
            Assert.Greater(studio.transform.InverseTransformPoint(studio.GateMount.position).z -
                entrance.localPosition.z, 7f);
        }

        [Test]
        public void StationLabelsUseFogAwareFontsWithCyrillicSupport()
        {
            var labels = Resources.Load<RadioStudio>("DistrictRadio").GetComponentsInChildren<TMPro.TMP_Text>(true);
            Assert.IsNotEmpty(labels);
            foreach (var label in labels)
            {
                if (label.text.Any(c => c >= 'А' && c <= 'я'))
                    Assert.AreEqual("Oswald 3D Lit", label.font.name, label.name);
                Assert.AreEqual("GoodCopBadCop/TMP 3D Lit", label.fontSharedMaterial.shader.name, label.name);
            }
        }

        [Test]
        public void StationPanelsHaveDedicatedDiegeticCameras()
        {
            var studio = Resources.Load<RadioStudio>("DistrictRadio");
            foreach (var panel in new[] { studio.Bay.transform, studio.Switch, studio.TowerSwitch })
            {
                var view = panel.GetComponent<RadioTuner>();
                Assert.IsInstanceOf<DiegeticViewController>(view, panel.name);
                var camera = new UnityEditor.SerializedObject(view).FindProperty("_viewCamera")
                    .objectReferenceValue as Unity.Cinemachine.CinemachineCamera;
                Assert.IsTrue(camera && camera.transform.IsChildOf(panel), panel.name);
                Assert.IsFalse(camera.gameObject.activeSelf, panel.name);
            }
        }

        [Test]
        public void AttendantUsesPointSampledCharacterArtAndRemovableRestraints()
        {
            var attendant = Resources.Load<RadioStudio>("DistrictRadio").OperatorPrefab;
            var skin = attendant.GetComponentInChildren<SkinnedMeshRenderer>().sharedMaterial;
            Assert.AreEqual("Toony Colors Pro 2/User/Character Shader", skin.shader.name);
            Assert.AreEqual(FilterMode.Point, skin.mainTexture.filterMode);

            var harness = attendant.transform.Find("Chair restraints");
            Assert.IsNotNull(harness);
            Assert.IsFalse(harness.gameObject.activeSelf);
            var mesh = harness.GetComponent<MeshFilter>().sharedMesh;
            Assert.AreEqual(mesh.vertexCount, mesh.uv.Length);
            var materials = harness.GetComponent<MeshRenderer>().sharedMaterials;
            Assert.AreEqual(mesh.subMeshCount, materials.Length);
            Assert.IsNotNull(materials[0].mainTexture);
        }

        [Test]
        public void StationSurfacesUseSketchAndPointFiltering()
        {
            var studio = Resources.Load<RadioStudio>("DistrictRadio");
            var surfaces = studio.GetComponentsInChildren<MeshRenderer>(true)
                // The shared entrance parts retain their original yard materials, checked above.
                .Where(renderer => !renderer.transform.IsChildOf(studio.GateMount)
                                && !renderer.transform.IsChildOf(studio.PadlockMount))
                .SelectMany(renderer => renderer.sharedMaterials).Concat(studio.YardSketch).Distinct();
            foreach (var material in surfaces)
            {
                Assert.IsNotNull(material);
                if (material.shader.name == "GoodCopBadCop/TMP 3D Lit") continue;
                // The sign face stays visible independently of the room's ambient light.
                if (material.name == "On air glass")
                    Assert.AreEqual("Universal Render Pipeline/Unlit", material.shader.name);
                else if (material.name != "Glass 1" && material.name != "Filament" && material.name != "Signal")
                    Assert.AreEqual("Toony Colors Pro 2/User/Sketch Shader", material.shader.name, material.name);
                foreach (string property in material.GetTexturePropertyNames())
                {
                    var texture = material.GetTexture(property);
                    if (texture != null)
                        Assert.AreEqual(FilterMode.Point, texture.filterMode, material.name + " " + property);
                }
            }
        }

        [TestCase(RadioPhase.CollectKey)]
        [TestCase(RadioPhase.UnlockGate)]
        [TestCase(RadioPhase.Signal)]
        [TestCase(RadioPhase.Search)]
        [TestCase(RadioPhase.Visited)]
        public void SparedBroadcasterRepeatsUntilTransmitterIsCut(RadioPhase phase)
        {
            var state = new RadioState { Phase = phase };
            Assert.IsTrue(state.Repeating);
            state.Disabled = true;
            Assert.IsFalse(state.Repeating);
            state.Disabled = false;
            Assert.IsTrue(state.Repeating);
            state.Attacked = true;
            Assert.IsFalse(state.Repeating);
        }

        [TestCase(false, false, false)]
        [TestCase(false, false, true)]
        [TestCase(true, false, false)]
        [TestCase(true, true, false)]
        public void DayAfterKeepsIndependentChoices(bool hit, bool dead, bool disabled)
        {
            var slot = new SaveSlot();
            var state = new RadioState
            {
                Phase = RadioPhase.Visited, Attacked = hit, Dead = dead, Disabled = disabled
            };
            state.Save(slot);
            var restored = RadioState.Load(JsonUtility.FromJson<SaveSlot>(JsonUtility.ToJson(slot)));
            Assert.IsTrue(restored.Investigated);
            Assert.AreEqual(hit, restored.Attacked);
            Assert.AreEqual(dead, restored.Dead);
            Assert.AreEqual(disabled, restored.Disabled);
            Assert.IsFalse(restored.Repeating);
            Assert.AreEqual(!dead && !disabled, restored.Audible);
        }

        [Test]
        public void TuningRequiresAllThreeDials()
        {
            var state = new RadioState { Phase = RadioPhase.Tuning, TargetGain = 65, TargetTrim = -24 };
            var dial = RadioTuning.Initial;
            dial.Turn(0, 31);
            Assert.IsFalse(dial.Aligned(state));
            dial.Turn(1, 37);
            Assert.IsFalse(dial.Aligned(state));
            dial.Turn(2, -22);
            Assert.IsTrue(dial.Aligned(state));
            Assert.AreEqual(1f, dial.Clarity(state));
            dial.Turn(0, 1);
            Assert.IsFalse(dial.Aligned(state));
            dial.Turn(0, -1);
            dial.Turn(1, -4);
            Assert.IsFalse(dial.Aligned(state));
        }

        [Test]
        public void DialsHavePhysicalStops()
        {
            var dial = RadioTuning.Initial;
            for (int i = 0; i < 3; i++)
            {
                dial.Turn(i, 1000);
                Assert.AreEqual(1f, dial.Fraction(i));
                dial.Turn(i, -1000);
                Assert.AreEqual(0f, dial.Fraction(i));
            }
        }

        [Test]
        public void RestoringSignalEndsLoopWithoutOverridingPower()
        {
            var state = new RadioState { Phase = RadioPhase.Tuning };
            Assert.IsTrue(state.Repeating);
            var slot = new SaveSlot();
            state.Save(slot);
            Assert.IsFalse(slot.RadioStationInvestigated);
            state.Phase = RadioPhase.Tower;
            state.Save(slot);
            Assert.IsTrue(state.NeedsTuning);
            Assert.IsFalse(slot.RadioStationInvestigated);
            state.Tuned = true;
            state.Phase = RadioPhase.Visited;
            state.Save(slot);
            Assert.IsTrue(slot.RadioStationInvestigated);
            Assert.IsFalse(state.Repeating);
            Assert.IsTrue(state.Audible);
            state.Disabled = true;
            Assert.IsFalse(state.Audible);
        }

        [Test]
        public void TowerAndBoothHaveSeparateWorldInstruments()
        {
            var studio = Resources.Load<RadioStudio>("DistrictRadio");
            var booth = studio.Switch.GetComponent<RadioTransmitter>();
            var relay = studio.TowerSwitch.GetComponent<RadioTransmitter>();
            Assert.IsFalse(booth.IsRelay);
            Assert.IsTrue(relay.IsRelay);
            foreach (var unit in new[] { booth, relay })
            {
                Assert.AreEqual(RenderMode.WorldSpace, unit.Panel.GetComponent<Canvas>().renderMode);
                Assert.AreEqual(3, unit.Panel.Knobs.Length);
                Assert.IsTrue(unit.Panel.Knobs.All(k => k.GetComponent<MeshRenderer>()));
                Assert.NotNull(unit.Panel.Trace.GetComponent<CanvasRenderer>());
            }
            var ends = studio.GetComponentsInChildren<ServiceLadder>();
            var foot = ends.Single(a => !a.Descending);
            var exit = ends.Single(a => a.Descending);
            Assert.AreEqual(foot.LandingGuard, exit.LandingGuard);
            Assert.NotNull(foot.Step);
            Assert.AreEqual(foot.Step, exit.Step);
            Assert.AreEqual(ServiceLadder.Height, exit.transform.position.y - foot.transform.position.y, .01f);
        }

        [Test]
        public void AttackAloneCannotCompleteVisit()
        {
            var slot = new SaveSlot();
            new RadioState { Phase = RadioPhase.Search, Attacked = true, Dead = true }.Save(slot);
            Assert.IsFalse(slot.RadioStationInvestigated);
        }

        [Test]
        public void StationHasOneBroadcastLightAndAnInteriorFogZone()
        {
            var studio = Resources.Load<RadioStudio>("DistrictRadio");
            var light = studio.GetComponentsInChildren<Light>(true).Single(l => l.enabled);
            Assert.IsTrue(light.transform.IsChildOf(studio.LiveSign.transform));
            var zone = studio.GetComponentInChildren<BunkerFogZone>(true);
            var box = zone.GetComponent<BoxCollider>();
            Assert.IsTrue(box.isTrigger);
            var bounds = new Bounds(box.center, box.size);
            foreach (var location in new[] { studio.Seat, studio.Switch, studio.Bay.transform })
                Assert.IsTrue(bounds.Contains(box.transform.InverseTransformPoint(location.position)), location.name);
            foreach (var location in new[] { studio.transform.Find("Station entrance"), studio.LadderFoot })
                Assert.IsFalse(bounds.Contains(box.transform.InverseTransformPoint(location.position)), location.name);
        }

        [Test]
        public void StationEntranceClearsStandingPlayerAndCamera()
        {
            var player = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/_GoodCopBadCop/_Prefabs/Game Systems/Player.prefab");
            var controller = player.GetComponent<CharacterController>();
            var camera = player.GetComponent<PlayerMovementController>().CameraTransform;
            float eyeHeight = player.transform.InverseTransformPoint(camera.position).y;
            float standingHeight = Mathf.Max(eyeHeight, controller.center.y + controller.height * .5f);

            var station = Resources.Load<RadioStudio>("DistrictRadio").transform;
            var walkway = station.Find("Walkway");
            float floor = walkway.localPosition.y + walkway.localScale.y * .5f;
            foreach (string name in new[] { "Entry beam", "Canopy", "Lamp" })
            {
                var overhead = station.Find(name);
                float clearance = overhead.localPosition.y - overhead.localScale.y * .5f - floor;
                Assert.Greater(clearance, standingHeight + controller.skinWidth, name);
            }
        }

        [Test]
        public void StudioRequiresEnteringRecordingRoom()
        {
            var studio = Resources.Load<RadioStudio>("DistrictRadio");
            Assert.IsNotNull(studio);
            Assert.IsNotNull(studio.OperatorPrefab.GetComponent<Unity.Netcode.NetworkObject>());
            Assert.IsNotNull(studio.Switch.GetComponent<RadioTransmitter>());
            Assert.IsNotNull(studio.LiveSign);
            Assert.IsTrue(studio.InsideBooth(studio.Seat.position));
            Assert.IsFalse(studio.InsideBooth(studio.Switch.position));
            Assert.IsFalse(studio.InsideBooth(studio.Bay.transform.position));
            Assert.Greater(Vector3.Distance(studio.Bay.transform.position, studio.Switch.position), 5);
            Assert.NotNull(studio.Watcher);
            Assert.IsFalse(studio.Watcher.gameObject.activeSelf);
            var divider = studio.transform.Find("Divider");
            var lintel = studio.transform.Cast<Transform>().Single(t =>
                t.name == "Lintel" && Mathf.Abs(t.localPosition.z - divider.localPosition.z) < .01f);
            var doorway = lintel.localPosition;
            doorway.y = 0;
            Assert.IsTrue(studio.InsideBooth(studio.transform.TransformPoint(doorway - Vector3.forward * .2f)));
            Assert.IsFalse(studio.InsideBooth(studio.transform.TransformPoint(doorway + Vector3.forward * .2f)));
            Assert.IsFalse(studio.InsideBooth(divider.position + studio.transform.forward * .25f));
            Assert.IsFalse(studio.InsideBooth(studio.Seat.position + Vector3.up * 3.6f));
            var back = studio.transform.Find("Back");
            Assert.IsTrue(studio.InsideBooth(back.TransformPoint(.43f, -.45f, 2f)));
            Assert.IsFalse(studio.InsideBooth(back.TransformPoint(.43f, -.45f, -2f)));
        }
    }
}
