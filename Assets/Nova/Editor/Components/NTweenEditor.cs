using System;
using Nova.Components;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using ValueKind = Nova.Components.nTween.Track.ValueKind;

namespace Nova.Editor.Components
{
    [CustomEditor(typeof(nTween))]
    public sealed class NTweenEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var player = (nTween)target;
            serializedObject.Update();
            bool addTrack = false;
            bool nextStage = false;
            EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(nTween.GroupKey)));
            EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(nTween.PlayOnEnable)));
            EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(nTween.UseUnscaledTime)));

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Tracks", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("Tracks in one stage run together. Next Stage waits for all of them. An empty Target uses this GameObject.", MessageType.Info);
            var tracks = serializedObject.FindProperty(nameof(nTween.Tracks));
            int stage = 1;
            for (int i = 0; i < tracks.arraySize; i++)
            {
                var track = tracks.GetArrayElementAtIndex(i);
                if (i > 0 && track.FindPropertyRelative(nameof(nTween.Track.NextStage)).boolValue) stage++;
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    if (DrawHeader(tracks, track, i, stage)) break;
                    if (track.isExpanded) DrawTrack(track, player.gameObject, i > 0);
                    DrawWarnings(track);
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(tracks.arraySize == 0 ? "+ Add Track" : "+ Parallel"))
                {
                    addTrack = true;
                    nextStage = false;
                }
                if (tracks.arraySize > 0 && GUILayout.Button("+ Next Stage"))
                {
                    addTrack = true;
                    nextStage = true;
                }
            }

            EditorGUILayout.Space();
            EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(nTween.OnCompleted)), true);
            serializedObject.ApplyModifiedProperties();
            if (addTrack) AddTrack(player, nextStage);
            if (Application.IsPlaying(player.gameObject)) DrawControls(player);
        }

        private static void AddTrack(nTween player, bool nextStage)
        {
            Undo.RecordObject(player, "Add nTween Track");
            var previous = player.Tracks ?? Array.Empty<nTween.Track>();
            var updated = new nTween.Track[previous.Length + 1];
            Array.Copy(previous, updated, previous.Length);
            updated[previous.Length] = new nTween.Track { NextStage = nextStage };
            player.Tracks = updated;
            EditorUtility.SetDirty(player);
            if (PrefabUtility.IsPartOfPrefabInstance(player))
            {
                PrefabUtility.RecordPrefabInstancePropertyModifications(player);
            }
        }

        private static bool DrawHeader(SerializedProperty tracks, SerializedProperty track, int index, int stage)
        {
            var kind = (nTween.TrackKind)track.FindPropertyRelative(nameof(nTween.Track.Kind)).intValue;
            var targetField = track.FindPropertyRelative(nameof(nTween.Track.Target));
            var target = targetField.objectReferenceValue;
            var name = target ? target.name : targetField.objectReferenceInstanceIDValue == 0 ? "Self" : "Missing";
            string title = $"Stage {stage}   {ObjectNames.NicifyVariableName(kind.ToString())}  ·  {name}";
            using (new EditorGUILayout.HorizontalScope())
            {
                track.isExpanded = EditorGUILayout.Foldout(track.isExpanded, title, true);
                using (new EditorGUI.DisabledScope(index == 0))
                    if (GUILayout.Button("↑", GUILayout.Width(24))) return tracks.MoveArrayElement(index, index - 1);
                using (new EditorGUI.DisabledScope(index + 1 == tracks.arraySize))
                    if (GUILayout.Button("↓", GUILayout.Width(24))) return tracks.MoveArrayElement(index, index + 1);
                if (GUILayout.Button("−", GUILayout.Width(24)))
                {
                    tracks.DeleteArrayElementAtIndex(index);
                    return true;
                }
            }
            return false;
        }

        private static void DrawTrack(SerializedProperty track, GameObject owner, bool canStartStage)
        {
            SerializedProperty Field(string name) => track.FindPropertyRelative(name);
            if (canStartStage) EditorGUILayout.PropertyField(Field(nameof(nTween.Track.NextStage)));
            var kindField = Field(nameof(nTween.Track.Kind));
            EditorGUILayout.PropertyField(kindField);
            var kind = (nTween.TrackKind)kindField.intValue;
            var type = nTween.Track.TargetType(kind);
            var targetField = Field(nameof(nTween.Track.Target));
            EditorGUILayout.PropertyField(targetField, new GUIContent($"Target ({type.Name})"));
            var go = targetField.objectReferenceValue as GameObject;
            if (go == null && targetField.objectReferenceInstanceIDValue == 0) go = owner;
            var component = go != null ? go.GetComponent(type) : null;
            if (component == null)
                EditorGUILayout.HelpBox($"Requires {type.Name}. This group cannot play until the target is valid.", MessageType.Warning);
            else if (kind == nTween.TrackKind.Fill && ((Image)component).type != Image.Type.Filled)
                EditorGUILayout.HelpBox("Set Image Type to Filled to see fillAmount change.", MessageType.Info);

            var valueKind = nTween.Track.ValueFor(kind);
            if (valueKind == ValueKind.Spline)
            {
                bool local = kind == nTween.TrackKind.MoveSplineLocal;
                EditorGUILayout.HelpBox((local ? "Parent-local" : "World") +
                    " positions. The second point is the start and the penultimate point is the end. The outer points control the tangents.", MessageType.Info);
                var points = Field(nameof(nTween.Track.SplinePoints));
                if (points.arraySize == 0 && go != null && GUILayout.Button("Create straight path from target"))
                {
                    var start = local ? go.transform.localPosition : go.transform.position;
                    points.arraySize = 4;
                    for (int i = 0; i < 4; i++)
                        points.GetArrayElementAtIndex(i).vector3Value = i < 2 ? start : start + Vector3.right;
                    points.isExpanded = true;
                }
                EditorGUILayout.PropertyField(points, true);
                EditorGUILayout.PropertyField(Field(nameof(nTween.Track.OrientToPath)));
            }
            var explicitFrom = Field(nameof(nTween.Track.ExplicitFrom));
            EditorGUILayout.PropertyField(explicitFrom);
            void DrawValue(string prefix)
            {
                var suffix = valueKind == ValueKind.Point ? "Point" : valueKind == ValueKind.Color ? "Color" :
                    valueKind == ValueKind.Vector ? "Vector" : "Value";
                var property = Field(prefix + suffix);
                if (valueKind == ValueKind.Normalized || valueKind == ValueKind.Spline)
                    EditorGUILayout.Slider(property, 0f, 1f, valueKind == ValueKind.Spline ? "Start Progress" : prefix);
                else
                    EditorGUILayout.PropertyField(property, new GUIContent(valueKind == ValueKind.Degrees ? prefix + " (degrees)" : prefix));
            }
            if (explicitFrom.boolValue) DrawValue("From");
            if (valueKind != ValueKind.Spline) DrawValue("To");
            EditorGUILayout.PropertyField(Field(nameof(nTween.Track.Duration)));
            EditorGUILayout.PropertyField(Field(nameof(nTween.Track.Delay)));
            var useCurve = Field(nameof(nTween.Track.UseCurve));
            var curve = Field(nameof(nTween.Track.Curve));
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.PropertyField(useCurve);
            if (EditorGUI.EndChangeCheck() && useCurve.boolValue && !(curve.animationCurveValue?.length > 0))
                curve.animationCurveValue = AnimationCurve.Linear(0f, 0f, 1f, 1f);
            EditorGUILayout.PropertyField(useCurve.boolValue ? curve : Field(nameof(nTween.Track.Ease)));
            DrawLoop(Field(nameof(nTween.Track.PingPongCycles)), Field(nameof(nTween.Track.RestartPlays)));
        }

        private enum LoopMode { Once, Restart, PingPong }

        private static void DrawLoop(SerializedProperty cycles, SerializedProperty restarts)
        {
            var mode = cycles.intValue != 0 ? LoopMode.PingPong : restarts.intValue != 0 ? LoopMode.Restart : LoopMode.Once;
            var next = (LoopMode)EditorGUILayout.EnumPopup("Loop", mode);
            if (next != mode)
            {
                cycles.intValue = next == LoopMode.PingPong ? 1 : 0;
                restarts.intValue = next == LoopMode.Restart ? 2 : 0;
            }
            if (next == LoopMode.PingPong) EditorGUILayout.PropertyField(cycles);
            if (next == LoopMode.Restart) EditorGUILayout.PropertyField(restarts, new GUIContent("Total Plays", restarts.tooltip));
        }

        private static void DrawWarnings(SerializedProperty track)
        {
            SerializedProperty Field(string name) => track.FindPropertyRelative(name);
            var duration = Field(nameof(nTween.Track.Duration)).floatValue;
            var delay = Field(nameof(nTween.Track.Delay)).floatValue;
            var cycles = Field(nameof(nTween.Track.PingPongCycles)).intValue;
            var restarts = Field(nameof(nTween.Track.RestartPlays)).intValue;
            if (!nTween.Track.IsTimingValid(duration, delay, cycles, restarts))
                EditorGUILayout.HelpBox("Invalid timing. Use non-negative seconds and a single loop mode. Infinite loops (-1) require Duration > 0. This group will be skipped.", MessageType.Warning);
            else if (cycles == -1 || restarts == -1)
                EditorGUILayout.HelpBox("Infinite looping keeps this stage running. Later stages and On Completed will never run. Stop the player to cancel.", MessageType.Info);

            var kind = (nTween.TrackKind)Field(nameof(nTween.Track.Kind)).intValue;
            if (nTween.Track.ValueFor(kind) == ValueKind.Spline && Field(nameof(nTween.Track.SplinePoints)).arraySize < 4)
                EditorGUILayout.HelpBox("A spline requires at least four points. This group will be skipped.", MessageType.Warning);
            if (Field(nameof(nTween.Track.UseCurve)).boolValue && !(Field(nameof(nTween.Track.Curve)).animationCurveValue?.length > 0))
                EditorGUILayout.HelpBox("Add a curve key or disable Use Curve. This group will be skipped.", MessageType.Warning);
        }

        private static void DrawControls(nTween player)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!player.isActiveAndEnabled || player.Tracks == null || player.Tracks.Length == 0))
                    if (GUILayout.Button("Play")) player.Play();
                var group = player.Current;
                using (new EditorGUI.DisabledScope(group == null))
                {
                    if (group != null && group.IsPaused)
                    {
                        if (GUILayout.Button("Resume")) player.Resume();
                    }
                    else if (GUILayout.Button("Pause")) player.Pause();
                    if (GUILayout.Button("Stop")) player.Stop();
                }
            }
        }

        public override bool RequiresConstantRepaint() =>
            target is nTween player && player.Current != null;
    }
}
