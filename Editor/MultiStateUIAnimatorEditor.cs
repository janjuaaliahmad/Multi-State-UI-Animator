using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using DG.Tweening;
using DG.DOTweenEditor;
using System.Collections.Generic;

namespace UiAnimator
{
    [CustomEditor(typeof(MultiStateUIAnimator))]
    public class MultiStateUIAnimatorEditor : UnityEditor.Editor
    {
        private MultiStateUIAnimator animator;
        private bool isPreviewing;
        private Dictionary<Transform, TransformSnapshot> snapshots = new Dictionary<Transform, TransformSnapshot>();

        private Dictionary<int, string> searchStrings = new Dictionary<int, string>();
        private Dictionary<int, int> activeFilterMask = new Dictionary<int, int>();
        private Dictionary<string, ReorderableList> elementLists = new Dictionary<string, ReorderableList>();

        // Clipboard for copy/paste across MultiStateUIAnimator inspectors (custom editor
        // replaces the default property UI, so Unity's built-in Copy Serialized doesn't work here).
        private static SerializableAnimationState _stateClipboard;
        private static UIAnimationElement _elementClipboard;

        private const int FILTER_NONE = 0;
        private const int FILTER_POSITION = 1 << 0;
        private const int FILTER_ROTATION = 1 << 1;
        private const int FILTER_SCALE = 1 << 2;
        private const int FILTER_FADE = 1 << 3;
        private const int FILTER_BEZIER = 1 << 4;
        private const int FILTER_SIZE = 1 << 5;
        private const int FILTER_ANCHORS = 1 << 6;

        private static readonly Color COLOR_POSITION = new Color(0.35f, 0.78f, 0.35f);
        private static readonly Color COLOR_ROTATION = new Color(1f, 0.7f, 0.3f);
        private static readonly Color COLOR_SCALE = new Color(0.4f, 0.65f, 1f);
        private static readonly Color COLOR_FADE = new Color(0.78f, 0.5f, 1f);
        private static readonly Color COLOR_BEZIER = new Color(0.35f, 0.9f, 0.9f);
        private static readonly Color COLOR_SIZE = new Color(1f, 0.45f, 0.55f);
        private static readonly Color COLOR_ANCHORS = new Color(0.95f, 0.8f, 0.35f);

        private struct TransformSnapshot
        {
            public Vector2 anchoredPosition;
            public Vector2 sizeDelta;
            public Vector2 anchorMin;
            public Vector2 anchorMax;
            public Vector2 offsetMin;
            public Vector2 offsetMax;
            public Vector3 localPosition;
            public Quaternion localRotation;
            public Vector3 localScale;
            public float alpha;
            public bool hadCanvasGroup;
            public bool isRect;
        }

        private void OnEnable()
        {
            animator = target as MultiStateUIAnimator;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            elementLists.Clear();
            searchStrings.Clear();
            activeFilterMask.Clear();
        }

        private void OnDisable()
        {
            StopAllPreviews();
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
        }

        private void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingEditMode)
                StopAllPreviews();
        }

        private void OnSceneGUI()
        {
            if (animator == null || animator.animationStates == null)
                return;

            for (int stateIndex = 0; stateIndex < animator.animationStates.Count; stateIndex++)
            {
                var state = animator.animationStates[stateIndex];
                if (state?.animationElements == null)
                    continue;

                for (int elementIndex = 0; elementIndex < state.animationElements.Count; elementIndex++)
                {
                    var element = state.animationElements[elementIndex];
                    if (element == null || element.animationType != EditorAnimationType.BezierPath)
                        continue;

                    var target = GetTarget(element);
                    if (target == null)
                        continue;

                    DrawBezierScenePath(state, stateIndex, elementIndex, element, target);
                }
            }
        }

        public override void OnInspectorGUI()
        {
            if (animator == null) return;
            serializedObject.Update();

            EditorGUILayout.LabelField("Multi-State UI Animator", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Use \u25B6 buttons to preview animations in editor without entering play mode.\n" +
                "Drag elements by the handle (\u2261) to reorder, \u2715 deletes an element. " +
                "Use Duplicate / Copy / Paste on states and elements (custom inspector blocks Unity's built-in copy).",
                MessageType.Info);
            EditorGUILayout.Space(10);

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Open Animation Editor", GUILayout.Height(25)))
                EditorApplication.ExecuteMenuItem("Tools/Generic Animation Editor");

            if (isPreviewing)
            {
                GUI.backgroundColor = new Color(1f, 0.3f, 0.3f);
                if (GUILayout.Button("\u25A0 Stop All Previews", GUILayout.Height(25), GUILayout.Width(140)))
                    StopAllPreviews();
                GUI.backgroundColor = Color.white;
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(5);
            DrawAnimationStates();

            serializedObject.ApplyModifiedProperties();
        }

        #region Drawing

        private void DrawAnimationStates()
        {
            var statesProp = serializedObject.FindProperty("animationStates");

            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField("Animation States", EditorStyles.boldLabel);

            for (int i = 0; i < statesProp.arraySize; i++)
                DrawState(statesProp.GetArrayElementAtIndex(i), i);

            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("+ Add State", GUILayout.Width(100)))
            {
                Undo.RecordObject(animator, "Add Animation State");
                animator.animationStates.Add(new SerializableAnimationState { stateName = "New State" });
                EditorUtility.SetDirty(animator);
                serializedObject.Update();
                elementLists.Clear();
            }
            EditorGUI.BeginDisabledGroup(_stateClipboard == null);
            if (GUILayout.Button("Paste State", GUILayout.Width(100)))
            {
                PasteStateAt(statesProp.arraySize);
            }
            EditorGUI.EndDisabledGroup();
            EditorGUI.BeginDisabledGroup(statesProp.arraySize == 0);
            if (GUILayout.Button("- Remove Last", GUILayout.Width(100)))
            {
                Undo.RecordObject(animator, "Remove Animation State");
                animator.animationStates.RemoveAt(animator.animationStates.Count - 1);
                EditorUtility.SetDirty(animator);
                serializedObject.Update();
                elementLists.Clear();
            }
            EditorGUI.EndDisabledGroup();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.EndVertical();
        }

        private void DrawState(SerializedProperty stateProp, int stateIndex)
        {
            var nameProp = stateProp.FindPropertyRelative("stateName");
            var elementsProp = stateProp.FindPropertyRelative("animationElements");
            string label = string.IsNullOrEmpty(nameProp.stringValue)
                ? $"State {stateIndex}" : nameProp.stringValue;

            EditorGUILayout.BeginVertical(EditorStyles.helpBox);

            EditorGUILayout.BeginHorizontal();
            stateProp.isExpanded = EditorGUILayout.Foldout(stateProp.isExpanded, label, true);

            GUI.backgroundColor = new Color(0.3f, 0.85f, 0.3f);
            if (GUILayout.Button("\u25B6 Play State", GUILayout.Width(90), GUILayout.Height(18)))
            {
                serializedObject.ApplyModifiedProperties();
                PlayStatePreview(stateIndex);
            }
            GUI.backgroundColor = Color.white;

            if (GUILayout.Button("Dup", GUILayout.Width(36), GUILayout.Height(18)))
                DuplicateState(stateIndex);

            if (GUILayout.Button("Copy", GUILayout.Width(44), GUILayout.Height(18)))
                CopyState(stateIndex);

            EditorGUI.BeginDisabledGroup(_stateClipboard == null);
            if (GUILayout.Button("Paste", GUILayout.Width(44), GUILayout.Height(18)))
                PasteStateAt(stateIndex + 1);
            EditorGUI.EndDisabledGroup();

            GUI.backgroundColor = new Color(1f, 0.45f, 0.45f);
            if (GUILayout.Button("\u2715", GUILayout.Width(24), GUILayout.Height(18)))
            {
                DeleteState(stateIndex);
                GUI.backgroundColor = Color.white;
                GUIUtility.ExitGUI();
            }
            GUI.backgroundColor = Color.white;
            EditorGUILayout.EndHorizontal();

            var descriptionProp = stateProp.FindPropertyRelative("description");

            // Surface the author notes even when the state is collapsed.
            if (!stateProp.isExpanded && !string.IsNullOrEmpty(descriptionProp.stringValue))
                EditorGUILayout.LabelField(descriptionProp.stringValue, EditorStyles.miniLabel);

            if (stateProp.isExpanded)
            {
                EditorGUI.indentLevel++;
                EditorGUILayout.PropertyField(nameProp, new GUIContent("State Name"));
                EditorGUILayout.PropertyField(descriptionProp,
                    new GUIContent("Description", "Notes on what this state is for and when it plays."));
                EditorGUILayout.PropertyField(stateProp.FindPropertyRelative("loops"));
                EditorGUILayout.PropertyField(stateProp.FindPropertyRelative("loopType"));
                EditorGUILayout.PropertyField(stateProp.FindPropertyRelative("startDelay"));
                EditorGUI.indentLevel--;

                DrawSearchAndFilter(stateIndex, elementsProp.arraySize);
                EditorGUILayout.Space(2);

                var list = GetOrCreateElementList(elementsProp, stateIndex);
                list.DoLayoutList();

                if (HasActiveFilter(stateIndex) && CountMatchingElements(elementsProp, stateIndex) == 0)
                    EditorGUILayout.HelpBox("No elements match the current search/filter.", MessageType.Info);
            }

            EditorGUILayout.EndVertical();
            EditorGUILayout.Space(2);
        }

        #endregion

        #region Search & Filter

        private void DrawSearchAndFilter(int stateIndex, int elementCount)
        {
            if (!searchStrings.ContainsKey(stateIndex)) searchStrings[stateIndex] = "";
            if (!activeFilterMask.ContainsKey(stateIndex)) activeFilterMask[stateIndex] = FILTER_NONE;

            EditorGUILayout.BeginVertical(EditorStyles.helpBox);

            // Search bar
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("\uD83D\uDD0D", GUILayout.Width(20));
            string newSearch = EditorGUILayout.TextField(searchStrings[stateIndex]);
            if (!string.IsNullOrEmpty(searchStrings[stateIndex]))
            {
                if (GUILayout.Button("\u2715", GUILayout.Width(20), GUILayout.Height(16)))
                {
                    newSearch = "";
                    GUI.FocusControl(null);
                }
            }
            searchStrings[stateIndex] = newSearch;
            EditorGUILayout.EndHorizontal();

            // Filter tags
            EditorGUILayout.BeginHorizontal();
            int mask = activeFilterMask[stateIndex];
            bool allActive = mask == FILTER_NONE;

            GUI.backgroundColor = allActive ? new Color(0.6f, 0.85f, 1f) : new Color(0.75f, 0.75f, 0.75f);
            if (GUILayout.Button("All", EditorStyles.miniButtonLeft, GUILayout.Height(18)))
                activeFilterMask[stateIndex] = FILTER_NONE;

            DrawFilterToggle(stateIndex, "Pos", FILTER_POSITION, COLOR_POSITION, EditorStyles.miniButtonMid);
            DrawFilterToggle(stateIndex, "Rot", FILTER_ROTATION, COLOR_ROTATION, EditorStyles.miniButtonMid);
            DrawFilterToggle(stateIndex, "Scl", FILTER_SCALE, COLOR_SCALE, EditorStyles.miniButtonMid);
            DrawFilterToggle(stateIndex, "Fade", FILTER_FADE, COLOR_FADE, EditorStyles.miniButtonMid);
            DrawFilterToggle(stateIndex, "Bez", FILTER_BEZIER, COLOR_BEZIER, EditorStyles.miniButtonMid);
            DrawFilterToggle(stateIndex, "Size", FILTER_SIZE, COLOR_SIZE, EditorStyles.miniButtonMid);
            DrawFilterToggle(stateIndex, "Anc", FILTER_ANCHORS, COLOR_ANCHORS, EditorStyles.miniButtonRight);

            GUI.backgroundColor = Color.white;
            EditorGUILayout.EndHorizontal();

            if (HasActiveFilter(stateIndex))
            {
                int matchCount = CountMatchingElements(null, stateIndex);
                EditorGUILayout.LabelField($"Showing {matchCount} / {elementCount} elements", EditorStyles.centeredGreyMiniLabel);
            }

            EditorGUILayout.EndVertical();
        }

        private void DrawFilterToggle(int stateIndex, string label, int flag, Color activeColor, GUIStyle style)
        {
            int mask = activeFilterMask[stateIndex];
            bool isOn = (mask & flag) != 0;

            GUI.backgroundColor = isOn ? activeColor : new Color(0.75f, 0.75f, 0.75f);
            if (GUILayout.Button(label, style, GUILayout.Height(18)))
            {
                mask ^= flag;
                activeFilterMask[stateIndex] = mask;
            }
        }

        private bool HasActiveFilter(int stateIndex)
        {
            string search = searchStrings.ContainsKey(stateIndex) ? searchStrings[stateIndex] : "";
            int mask = activeFilterMask.ContainsKey(stateIndex) ? activeFilterMask[stateIndex] : FILTER_NONE;
            return !string.IsNullOrEmpty(search) || mask != FILTER_NONE;
        }

        private bool ElementMatchesFilter(SerializedProperty elemProp, int stateIndex)
        {
            int mask = activeFilterMask.ContainsKey(stateIndex) ? activeFilterMask[stateIndex] : FILTER_NONE;
            string search = searchStrings.ContainsKey(stateIndex) ? searchStrings[stateIndex] : "";

            if (mask != FILTER_NONE)
            {
                var animType = (EditorAnimationType)elemProp.FindPropertyRelative("animationType").enumValueIndex;
                int typeFlag = AnimationTypeToFlag(animType);
                if ((mask & typeFlag) == 0) return false;
            }

            if (!string.IsNullOrEmpty(search))
            {
                var targetProp = elemProp.FindPropertyRelative("targetTransform");
                string targetName = targetProp.objectReferenceValue != null
                    ? targetProp.objectReferenceValue.name : "";
                if (targetName.IndexOf(search, System.StringComparison.OrdinalIgnoreCase) < 0)
                    return false;
            }

            return true;
        }

        private int AnimationTypeToFlag(EditorAnimationType type)
        {
            switch (type)
            {
                case EditorAnimationType.Position: return FILTER_POSITION;
                case EditorAnimationType.Rotation: return FILTER_ROTATION;
                case EditorAnimationType.Scale: return FILTER_SCALE;
                case EditorAnimationType.Fade: return FILTER_FADE;
                case EditorAnimationType.BezierPath: return FILTER_BEZIER;
                case EditorAnimationType.Size: return FILTER_SIZE;
                case EditorAnimationType.Anchors: return FILTER_ANCHORS;
                default: return 0;
            }
        }

        private int CountMatchingElements(SerializedProperty elementsProp, int stateIndex)
        {
            if (elementsProp == null && animator.animationStates != null && stateIndex < animator.animationStates.Count)
            {
                var prop = serializedObject.FindProperty($"animationStates.Array.data[{stateIndex}].animationElements");
                elementsProp = prop;
            }
            if (elementsProp == null) return 0;

            int matching = 0;
            for (int i = 0; i < elementsProp.arraySize; i++)
            {
                if (ElementMatchesFilter(elementsProp.GetArrayElementAtIndex(i), stateIndex))
                    matching++;
            }
            return matching;
        }

        #endregion

        #region ReorderableList

        private ReorderableList GetOrCreateElementList(SerializedProperty elementsProp, int stateIndex)
        {
            string key = elementsProp.propertyPath;
            if (!elementLists.TryGetValue(key, out var list))
            {
                list = new ReorderableList(serializedObject, elementsProp, true, true, true, true);

                int si = stateIndex;

                list.drawHeaderCallback = (Rect rect) =>
                {
                    float pasteW = 70f;
                    Rect labelRect = new Rect(rect.x, rect.y, rect.width - pasteW - 4f, rect.height);
                    EditorGUI.LabelField(labelRect, $"Elements ({list.serializedProperty.arraySize})  \u2261 drag to reorder");

                    Rect pasteRect = new Rect(rect.xMax - pasteW, rect.y, pasteW, rect.height);
                    using (new EditorGUI.DisabledScope(_elementClipboard == null))
                    {
                        if (GUI.Button(pasteRect, "Paste Elem", EditorStyles.miniButton))
                        {
                            PasteElementAt(si, list.serializedProperty.arraySize);
                            GUIUtility.ExitGUI();
                        }
                    }
                };

                list.drawElementCallback = (Rect rect, int index, bool isActive, bool isFocused) =>
                {
                    var elemProp = list.serializedProperty.GetArrayElementAtIndex(index);
                    if (!ElementMatchesFilter(elemProp, si)) return;
                    DrawListElement(rect, elemProp, si, index, list.serializedProperty);
                };

                list.elementHeightCallback = (int index) =>
                {
                    var elemProp = list.serializedProperty.GetArrayElementAtIndex(index);
                    if (!ElementMatchesFilter(elemProp, si)) return 0;
                    return GetListElementHeight(elemProp);
                };

                elementLists[key] = list;
            }

            list.serializedProperty = elementsProp;
            return list;
        }

        private void DrawListElement(Rect rect, SerializedProperty elemProp, int stateIndex, int index,
            SerializedProperty arrayProp)
        {
            float lineH = EditorGUIUtility.singleLineHeight;
            float y = rect.y + 2;
            float spacing = 2f;

            // --- Header row ---
            // Keep the far-left strip clear so the ReorderableList drag handle (\u2261) stays grabbable:
            // drawing the foldout over it made clicks there toggle the foldout instead of starting a drag.
            const float handleWidth = 18f;
            const float badgeWidth = 38f;
            const float playWidth = 26f;
            const float dupWidth = 32f;
            const float copyWidth = 40f;
            const float deleteWidth = 24f;
            const float buttonGap = 2f;

            float contentX = rect.x + handleWidth;
            float rightButtonsWidth = playWidth + buttonGap + dupWidth + buttonGap + copyWidth + buttonGap + deleteWidth;
            float rightButtonsStart = rect.xMax - rightButtonsWidth;

            // Element label
            var targetProp = elemProp.FindPropertyRelative("targetTransform");
            var animTypeProp = elemProp.FindPropertyRelative("animationType");
            var animType = (EditorAnimationType)animTypeProp.enumValueIndex;

            string targetName = targetProp.objectReferenceValue != null
                ? targetProp.objectReferenceValue.name : "(none)";
            string elemLabel = $"[{index}] {targetName}";

            // Type badge
            string badge;
            Color badgeColor;
            GetTypeBadge(animType, out badge, out badgeColor);

            // Foldout label: spans from the handle strip up to the badge (which sits just before the buttons).
            float badgeX = rightButtonsStart - buttonGap - badgeWidth;
            Rect foldoutRect = new Rect(contentX, y, Mathf.Max(20f, badgeX - contentX - 4f), lineH);
            elemProp.isExpanded = EditorGUI.Foldout(foldoutRect, elemProp.isExpanded, elemLabel, true);

            // Badge
            var prevBg = GUI.backgroundColor;
            GUI.backgroundColor = badgeColor;
            Rect badgeRect = new Rect(badgeX, y, badgeWidth, lineH);
            GUI.Label(badgeRect, badge, EditorStyles.miniButton);
            GUI.backgroundColor = prevBg;

            float btnX = rightButtonsStart;

            // Play button
            GUI.backgroundColor = new Color(0.5f, 0.7f, 1f);
            Rect playRect = new Rect(btnX, y, playWidth, lineH);
            if (GUI.Button(playRect, "\u25B6"))
            {
                serializedObject.ApplyModifiedProperties();
                PlayElementPreview(stateIndex, index);
            }
            GUI.backgroundColor = Color.white;
            btnX += playWidth + buttonGap;

            // Duplicate element
            Rect dupRect = new Rect(btnX, y, dupWidth, lineH);
            if (GUI.Button(dupRect, "Dup"))
            {
                DuplicateElement(stateIndex, index);
                GUIUtility.ExitGUI();
            }
            btnX += dupWidth + buttonGap;

            // Copy element
            Rect copyRect = new Rect(btnX, y, copyWidth, lineH);
            if (GUI.Button(copyRect, "Copy"))
                CopyElement(stateIndex, index);
            btnX += copyWidth + buttonGap;

            // Delete button (reordering is handled by the ReorderableList drag handle on the left).
            GUI.backgroundColor = new Color(1f, 0.45f, 0.45f);
            Rect deleteRect = new Rect(btnX, y, deleteWidth, lineH);
            if (GUI.Button(deleteRect, "\u2715"))
            {
                arrayProp.DeleteArrayElementAtIndex(index);
                serializedObject.ApplyModifiedProperties();
                GUI.backgroundColor = Color.white;
                // The array changed mid-draw; abort this GUI pass so the list is rebuilt cleanly.
                GUIUtility.ExitGUI();
            }
            GUI.backgroundColor = Color.white;

            y += lineH + spacing;

            // --- Expanded content ---
            if (elemProp.isExpanded)
            {
                Rect contentRect = new Rect(contentX, y, rect.width - handleWidth, 0);
                DrawElementContentRect(contentRect, elemProp, true);
            }
        }

        private float GetListElementHeight(SerializedProperty elemProp)
        {
            float lineH = EditorGUIUtility.singleLineHeight;
            float spacing = 2f;
            float headerHeight = lineH + 4;

            if (!elemProp.isExpanded)
                return headerHeight;

            float contentHeight = MeasureElementContentHeight(elemProp);
            return headerHeight + contentHeight + spacing;
        }

        #endregion

        #region Element Content (Rect-based)

        private float DrawElementContentRect(Rect rect, SerializedProperty elem, bool draw)
        {
            float y = rect.y;
            float x = rect.x;
            float w = rect.width;
            float spacing = 2f;

            y += DrawPropRow(x, y, w, elem.FindPropertyRelative("targetTransform"), draw) + spacing;

            var animTypeProp = elem.FindPropertyRelative("animationType");
            y += DrawPropRow(x, y, w, animTypeProp, draw) + spacing;
            var animType = (EditorAnimationType)animTypeProp.enumValueIndex;

            var useStartProp = elem.FindPropertyRelative("useStartValues");
            y += DrawPropRow(x, y, w, useStartProp, draw) + spacing;

            y += DrawPropRow(x, y, w, elem.FindPropertyRelative("delay"), draw) + spacing;
            y += DrawPropRow(x, y, w, elem.FindPropertyRelative("duration"), draw) + spacing;
            y += DrawPropRow(x, y, w, elem.FindPropertyRelative("doesJoinAnimation"), draw) + spacing;
            //y += DrawPropRow(x, y, w, elem.FindPropertyRelative("injectSequenceAfter"), draw) + spacing;

            var useCustomCurveProp = elem.FindPropertyRelative("useCustomCurve");
            y += DrawPropRow(x, y, w, useCustomCurveProp, draw) + spacing;

            if (useCustomCurveProp.boolValue)
                y += DrawPropRow(x, y, w, elem.FindPropertyRelative("customCurve"), draw) + spacing;
            else
                y += DrawPropRow(x, y, w, elem.FindPropertyRelative("easeType"), draw) + spacing;

            if (useStartProp.boolValue)
            {
                switch (animType)
                {
                    case EditorAnimationType.Position:
                        y += DrawPropRow(x, y, w, elem.FindPropertyRelative("startPosition"), draw) + spacing;
                        break;
                    case EditorAnimationType.Rotation:
                        y += DrawPropRow(x, y, w, elem.FindPropertyRelative("startRotation"), draw) + spacing;
                        break;
                    case EditorAnimationType.Scale:
                        y += DrawPropRow(x, y, w, elem.FindPropertyRelative("startScale"), draw) + spacing;
                        break;
                    case EditorAnimationType.Fade:
                        y += DrawPropRow(x, y, w, elem.FindPropertyRelative("startAlpha"), draw) + spacing;
                        break;
                    case EditorAnimationType.Size:
                        y += DrawPropRow(x, y, w, elem.FindPropertyRelative("startSize"), draw) + spacing;
                        break;
                    case EditorAnimationType.Anchors:
                        y += DrawPropRow(x, y, w, elem.FindPropertyRelative("startAnchorMin"), draw) + spacing;
                        y += DrawPropRow(x, y, w, elem.FindPropertyRelative("startAnchorMax"), draw) + spacing;
                        break;
                    case EditorAnimationType.BezierPath:
                        y += DrawPropRow(x, y, w, elem.FindPropertyRelative("bezierStartTransform"), draw) + spacing;
                        y += DrawPropRow(x, y, w, elem.FindPropertyRelative("startPosition"), draw) + spacing;
                        break;
                }
            }

            switch (animType)
            {
                case EditorAnimationType.Position:
                    y += DrawPropRow(x, y, w, elem.FindPropertyRelative("targetPosition"), draw) + spacing;
                    var usePosOffset = elem.FindPropertyRelative("usePositionOffsetCurve");
                    y += DrawPropRow(x, y, w, usePosOffset, draw) + spacing;
                    if (usePosOffset.boolValue)
                        y += DrawPropRow(x, y, w, elem.FindPropertyRelative("positionOffsetCurve"), draw) + spacing;
                    break;
                case EditorAnimationType.Rotation:
                    y += DrawPropRow(x, y, w, elem.FindPropertyRelative("targetRotation"), draw) + spacing;
                    y += DrawPropRow(x, y, w, elem.FindPropertyRelative("useLocalRotation"), draw) + spacing;
                    var useRotOffset = elem.FindPropertyRelative("useRotationOffsetCurve");
                    y += DrawPropRow(x, y, w, useRotOffset, draw) + spacing;
                    if (useRotOffset.boolValue)
                        y += DrawPropRow(x, y, w, elem.FindPropertyRelative("rotationOffsetCurve"), draw) + spacing;
                    break;
                case EditorAnimationType.Scale:
                    y += DrawPropRow(x, y, w, elem.FindPropertyRelative("targetScale"), draw) + spacing;
                    y += DrawPropRow(x, y, w, elem.FindPropertyRelative("scaleWidthFromCanvas"), draw) + spacing;
                    var scaleRefFlag = elem.FindPropertyRelative("scaleWidthFromReference");
                    y += DrawPropRow(x, y, w, scaleRefFlag, draw) + spacing;
                    if (scaleRefFlag.boolValue)
                        y += DrawPropRow(x, y, w, elem.FindPropertyRelative("scaleWidthReference"), draw) + spacing;
                    var useScaleOffset = elem.FindPropertyRelative("useScaleOffsetCurve");
                    y += DrawPropRow(x, y, w, useScaleOffset, draw) + spacing;
                    if (useScaleOffset.boolValue)
                        y += DrawPropRow(x, y, w, elem.FindPropertyRelative("scaleOffsetCurve"), draw) + spacing;
                    break;
                case EditorAnimationType.Fade:
                    y += DrawPropRow(x, y, w, elem.FindPropertyRelative("targetAlpha"), draw) + spacing;
                    break;
                case EditorAnimationType.Size:
                    y += DrawPropRow(x, y, w, elem.FindPropertyRelative("targetSize"), draw) + spacing;
                    y += DrawPropRow(x, y, w, elem.FindPropertyRelative("sizeWidthFromCanvas"), draw) + spacing;
                    break;
                case EditorAnimationType.Anchors:
                    y += DrawPropRow(x, y, w, elem.FindPropertyRelative("targetAnchorMin"), draw) + spacing;
                    y += DrawPropRow(x, y, w, elem.FindPropertyRelative("targetAnchorMax"), draw) + spacing;
                    break;
                case EditorAnimationType.BezierPath:
                    y += DrawPropRow(x, y, w, elem.FindPropertyRelative("bezierEndTransform"), draw) + spacing;
                    y += DrawPropRow(x, y, w, elem.FindPropertyRelative("targetPosition"), draw) + spacing;
                    var useCubic = elem.FindPropertyRelative("useCubicBezier");
                    y += DrawPropRow(x, y, w, useCubic, draw) + spacing;
                    y += DrawPropRow(x, y, w, elem.FindPropertyRelative("bezierControlPoint1"), draw) + spacing;
                    if (useCubic.boolValue)
                        y += DrawPropRow(x, y, w, elem.FindPropertyRelative("bezierControlPoint2"), draw) + spacing;
                    break;
            }

            // Quick set buttons
            var targetProp = elem.FindPropertyRelative("targetTransform");
            if (targetProp.objectReferenceValue != null)
            {
                float btnH = EditorGUIUtility.singleLineHeight;
                if (draw)
                    DrawQuickSetButtonsRect(new Rect(x, y, w, btnH), elem, animType);
                y += btnH + spacing;
            }

            // Events
            var eventProp = elem.FindPropertyRelative("onAnimationComplete");
            float eventH = EditorGUI.GetPropertyHeight(eventProp, true);
            if (draw) EditorGUI.PropertyField(new Rect(x, y, w, eventH), eventProp, true);
            y += eventH + spacing;

            return y - rect.y;
        }

        private float MeasureElementContentHeight(SerializedProperty elem)
        {
            Rect measureRect = new Rect(0, 0, EditorGUIUtility.currentViewWidth - 60, 0);
            return DrawElementContentRect(measureRect, elem, false);
        }

        private float DrawPropRow(float x, float y, float w, SerializedProperty prop, bool draw)
        {
            float h = EditorGUI.GetPropertyHeight(prop, true);
            if (draw) EditorGUI.PropertyField(new Rect(x, y, w, h), prop);
            return h;
        }

        private void DrawQuickSetButtonsRect(Rect rect, SerializedProperty elem, EditorAnimationType animType)
        {
            var targetProp = elem.FindPropertyRelative("targetTransform");
            Transform target = targetProp.objectReferenceValue as Transform;
            if (target == null) return;

            RectTransform rectTransform = target as RectTransform;
            bool useStart = elem.FindPropertyRelative("useStartValues").boolValue;

            if (useStart)
            {
                float half = (rect.width - 4) * 0.5f;
                if (GUI.Button(new Rect(rect.x, rect.y, half, rect.height), "Set Current as Start"))
                    SetCurrentValues(elem, animType, target, rectTransform, true);
                if (GUI.Button(new Rect(rect.x + half + 4, rect.y, half, rect.height), "Set Current as Target"))
                    SetCurrentValues(elem, animType, target, rectTransform, false);
            }
            else
            {
                if (GUI.Button(rect, "Set Current as Target"))
                    SetCurrentValues(elem, animType, target, rectTransform, false);
            }
        }

        private void SetCurrentValues(SerializedProperty elem, EditorAnimationType animType,
            Transform target, RectTransform rect, bool isStart)
        {
            string prefix = isStart ? "start" : "target";

            switch (animType)
            {
                case EditorAnimationType.Position:
                    var posProp = elem.FindPropertyRelative($"{prefix}Position");
                    if (rect != null)
                        posProp.vector3Value = new Vector3(rect.anchoredPosition.x, rect.anchoredPosition.y, 0);
                    else
                        posProp.vector3Value = target.localPosition;
                    break;
                case EditorAnimationType.Rotation:
                    elem.FindPropertyRelative($"{prefix}Rotation").vector3Value = target.localEulerAngles;
                    break;
                case EditorAnimationType.Scale:
                    elem.FindPropertyRelative($"{prefix}Scale").vector3Value = target.localScale;
                    break;
                case EditorAnimationType.Fade:
                    var cg = target.GetComponent<CanvasGroup>();
                    elem.FindPropertyRelative($"{prefix}Alpha").floatValue = cg != null ? cg.alpha : 1f;
                    break;
                case EditorAnimationType.Size:
                    if (rect != null)
                        elem.FindPropertyRelative($"{prefix}Size").vector2Value = rect.sizeDelta;
                    break;
                case EditorAnimationType.Anchors:
                    if (rect != null)
                    {
                        elem.FindPropertyRelative($"{prefix}AnchorMin").vector2Value = rect.anchorMin;
                        elem.FindPropertyRelative($"{prefix}AnchorMax").vector2Value = rect.anchorMax;
                    }
                    break;
                case EditorAnimationType.BezierPath:
                    var bezierPosProp = elem.FindPropertyRelative($"{prefix}Position");
                    if (rect != null)
                        bezierPosProp.vector3Value = new Vector3(rect.anchoredPosition.x, rect.anchoredPosition.y, 0);
                    else
                        bezierPosProp.vector3Value = target.localPosition;
                    break;
            }
        }

        private void GetTypeBadge(EditorAnimationType type, out string label, out Color color)
        {
            switch (type)
            {
                case EditorAnimationType.Position:
                    label = "POS";
                    color = COLOR_POSITION;
                    return;
                case EditorAnimationType.Rotation:
                    label = "ROT";
                    color = COLOR_ROTATION;
                    return;
                case EditorAnimationType.Scale:
                    label = "SCL";
                    color = COLOR_SCALE;
                    return;
                case EditorAnimationType.Fade:
                    label = "FDE";
                    color = COLOR_FADE;
                    return;
                case EditorAnimationType.BezierPath:
                    label = "BZR";
                    color = COLOR_BEZIER;
                    return;
                case EditorAnimationType.Size:
                    label = "SIZE";
                    color = COLOR_SIZE;
                    return;
                case EditorAnimationType.Anchors:
                    label = "ANC";
                    color = COLOR_ANCHORS;
                    return;
                default:
                    label = "???";
                    color = Color.gray;
                    return;
            }
        }

        #endregion

        #region Scene Visualization

        private void DrawBezierScenePath(SerializableAnimationState state, int stateIndex, int elementIndex, UIAnimationElement element, Transform target)
        {
            Vector3 startLocal = GetBezierStartLocalPoint(element, target);
            Vector3 endLocal = GetBezierEndLocalPoint(element, target);

            Vector3 startWorld = ConvertLocalAnimationPointToWorld(target, startLocal);
            Vector3 endWorld = ConvertLocalAnimationPointToWorld(target, endLocal);

            Vector3 control1World;
            Vector3 control2World;

            if (element.useCubicBezier)
            {
                control1World = ConvertLocalAnimationPointToWorld(target, element.bezierControlPoint1);
                control2World = ConvertLocalAnimationPointToWorld(target, element.bezierControlPoint2);
            }
            else
            {
                // Convert quadratic control point to cubic tangents for Handles.DrawBezier
                Vector3 quadControlWorld = ConvertLocalAnimationPointToWorld(target, element.bezierControlPoint1);
                control1World = startWorld + ((quadControlWorld - startWorld) * (2f / 3f));
                control2World = endWorld + ((quadControlWorld - endWorld) * (2f / 3f));
            }

            Handles.color = new Color(COLOR_BEZIER.r, COLOR_BEZIER.g, COLOR_BEZIER.b, 0.9f);
            Handles.DrawBezier(startWorld, endWorld, control1World, control2World, Handles.color, null, 2f);

            Handles.color = new Color(COLOR_BEZIER.r, COLOR_BEZIER.g, COLOR_BEZIER.b, 0.35f);
            Handles.DrawDottedLine(startWorld, control1World, 3f);
            Handles.DrawDottedLine(endWorld, control2World, 3f);

            DrawPointHandle(startWorld, new Color(0.3f, 1f, 0.3f, 0.9f));
            DrawPointHandle(endWorld, new Color(1f, 0.3f, 0.3f, 0.9f));

            if (element.useCubicBezier)
            {
                DrawPointHandle(control1World, new Color(COLOR_BEZIER.r, COLOR_BEZIER.g, COLOR_BEZIER.b, 0.95f));
                DrawPointHandle(control2World, new Color(COLOR_BEZIER.r, COLOR_BEZIER.g, COLOR_BEZIER.b, 0.95f));
            }
            else
            {
                Vector3 quadControlWorld = ConvertLocalAnimationPointToWorld(target, element.bezierControlPoint1);
                DrawPointHandle(quadControlWorld, new Color(COLOR_BEZIER.r, COLOR_BEZIER.g, COLOR_BEZIER.b, 0.95f));
            }

            var labelStyle = new GUIStyle(EditorStyles.miniBoldLabel);
            labelStyle.normal.textColor = COLOR_BEZIER;
            string stateName = string.IsNullOrEmpty(state?.stateName) ? $"State {stateIndex}" : state.stateName;
            Handles.Label(startWorld + Vector3.up * (HandleUtility.GetHandleSize(startWorld) * 0.2f),
                $"{stateName} [#{elementIndex}] BezierPath",
                labelStyle);
        }

        private void DrawPointHandle(Vector3 position, Color color)
        {
            float size = HandleUtility.GetHandleSize(position) * 0.04f;
            Handles.color = color;
            Handles.SphereHandleCap(0, position, Quaternion.identity, size, EventType.Repaint);
        }

        private Vector3 GetBezierStartLocalPoint(UIAnimationElement element, Transform target)
        {
            if (element.bezierStartTransform != null)
            {
                return ConvertWorldPointToAnimationPoint(target, element.bezierStartTransform.position);
            }

            if (element.useStartValues)
                return element.startPosition;

            var rect = target as RectTransform;
            if (rect != null)
            {
                return new Vector3(rect.anchoredPosition.x, rect.anchoredPosition.y, 0f);
            }

            return target.localPosition;
        }

        private Vector3 GetBezierEndLocalPoint(UIAnimationElement element, Transform target)
        {
            if (element.bezierEndTransform != null)
            {
                return ConvertWorldPointToAnimationPoint(target, element.bezierEndTransform.position);
            }

            return element.targetPosition;
        }

        private Vector3 ConvertLocalAnimationPointToWorld(Transform target, Vector3 localPoint)
        {
            var rect = target as RectTransform;
            if (rect != null)
            {
                var parentRect = rect.parent as RectTransform;
                if (parentRect != null)
                    return parentRect.TransformPoint(localPoint);
            }

            if (target.parent != null)
                return target.parent.TransformPoint(localPoint);

            return target.TransformPoint(localPoint);
        }

        private Vector3 ConvertWorldPointToAnimationPoint(Transform target, Vector3 worldPoint)
        {
            var rect = target as RectTransform;
            if (rect != null)
            {
                var parentRect = rect.parent as RectTransform;
                if (parentRect != null)
                    return parentRect.InverseTransformPoint(worldPoint);
            }

            if (target.parent != null)
                return target.parent.InverseTransformPoint(worldPoint);

            return target.InverseTransformPoint(worldPoint);
        }

        #endregion

        #region Copy / Paste / Duplicate

        private void CopyState(int stateIndex)
        {
            if (!TryGetState(stateIndex, out var state))
                return;

            _stateClipboard = state.Clone(nameSuffix: "");
            // Keep original name on the clipboard; Paste/Duplicate adds " Copy" when inserting.
            _stateClipboard.stateName = state.stateName;
            Debug.Log($"[MultiStateUIAnimator] Copied state '{state.stateName}' ({_stateClipboard.animationElements.Count} elements).");
        }

        private void DuplicateState(int stateIndex)
        {
            if (!TryGetState(stateIndex, out var state))
                return;

            Undo.RecordObject(animator, "Duplicate Animation State");
            animator.animationStates.Insert(stateIndex + 1, state.Clone());
            EditorUtility.SetDirty(animator);
            RefreshAfterStructuralChange();
        }

        private void PasteStateAt(int insertIndex)
        {
            if (_stateClipboard == null)
                return;

            Undo.RecordObject(animator, "Paste Animation State");
            insertIndex = Mathf.Clamp(insertIndex, 0, animator.animationStates.Count);
            var pasted = _stateClipboard.Clone(nameSuffix: " Copy");
            animator.animationStates.Insert(insertIndex, pasted);
            EditorUtility.SetDirty(animator);
            RefreshAfterStructuralChange();
        }

        private void DeleteState(int stateIndex)
        {
            if (animator.animationStates == null || stateIndex < 0 || stateIndex >= animator.animationStates.Count)
                return;

            Undo.RecordObject(animator, "Delete Animation State");
            animator.animationStates.RemoveAt(stateIndex);
            EditorUtility.SetDirty(animator);
            RefreshAfterStructuralChange();
        }

        private void CopyElement(int stateIndex, int elementIndex)
        {
            if (!TryGetElement(stateIndex, elementIndex, out var element))
                return;

            _elementClipboard = element.Clone();
            string targetName = element.targetTransform != null ? element.targetTransform.name : "(none)";
            Debug.Log($"[MultiStateUIAnimator] Copied element '{targetName}' ({element.animationType}).");
        }

        private void DuplicateElement(int stateIndex, int elementIndex)
        {
            if (!TryGetElement(stateIndex, elementIndex, out var element))
                return;

            Undo.RecordObject(animator, "Duplicate Animation Element");
            animator.animationStates[stateIndex].animationElements.Insert(elementIndex + 1, element.Clone());
            EditorUtility.SetDirty(animator);
            RefreshAfterStructuralChange();
        }

        private void PasteElementAt(int stateIndex, int insertIndex)
        {
            if (_elementClipboard == null || !TryGetState(stateIndex, out var state))
                return;

            Undo.RecordObject(animator, "Paste Animation Element");
            insertIndex = Mathf.Clamp(insertIndex, 0, state.animationElements.Count);
            state.animationElements.Insert(insertIndex, _elementClipboard.Clone());
            EditorUtility.SetDirty(animator);
            RefreshAfterStructuralChange();
        }

        private bool TryGetState(int stateIndex, out SerializableAnimationState state)
        {
            state = null;
            if (animator.animationStates == null || stateIndex < 0 || stateIndex >= animator.animationStates.Count)
                return false;
            state = animator.animationStates[stateIndex];
            return state != null;
        }

        private bool TryGetElement(int stateIndex, int elementIndex, out UIAnimationElement element)
        {
            element = null;
            if (!TryGetState(stateIndex, out var state) || state.animationElements == null)
                return false;
            if (elementIndex < 0 || elementIndex >= state.animationElements.Count)
                return false;
            element = state.animationElements[elementIndex];
            return element != null;
        }

        private void RefreshAfterStructuralChange()
        {
            serializedObject.Update();
            elementLists.Clear();
            Repaint();
        }

        #endregion

        #region Preview System

        private void PlayStatePreview(int stateIndex)
        {
            if (EditorApplication.isPlaying) return;
            if (animator.animationStates == null || stateIndex >= animator.animationStates.Count) return;

            StopAllPreviews();

            var state = animator.animationStates[stateIndex];
            if (state?.animationElements == null || state.animationElements.Count == 0) return;

            foreach (var element in state.animationElements)
            {
                var t = GetTarget(element);
                if (t != null && !snapshots.ContainsKey(t))
                    snapshots[t] = TakeSnapshot(t);
            }

            foreach (var element in state.animationElements)
            {
                if (!element.useStartValues) continue;
                var t = GetTarget(element);
                if (t != null) ApplyStartValues(t, element);
            }

            var sequence = DOTween.Sequence();
            foreach (var element in state.animationElements)
            {
                var t = GetTarget(element);
                if (t == null) continue;
                var tween = CreateEditorTween(t, element);
                if (tween == null) continue;

                if (element.doesJoinAnimation)
                    sequence.Join(tween);
                else
                    sequence.Append(tween);
            }

            BeginPreview(sequence);
        }

        private void PlayElementPreview(int stateIndex, int elemIndex)
        {
            if (EditorApplication.isPlaying) return;
            if (animator.animationStates == null || stateIndex >= animator.animationStates.Count) return;

            var state = animator.animationStates[stateIndex];
            if (state?.animationElements == null || elemIndex >= state.animationElements.Count) return;

            StopAllPreviews();

            var element = state.animationElements[elemIndex];
            var t = GetTarget(element);
            if (t == null) return;

            if (!snapshots.ContainsKey(t))
                snapshots[t] = TakeSnapshot(t);

            if (element.useStartValues)
                ApplyStartValues(t, element);

            var tween = CreateEditorTween(t, element);
            if (tween == null) return;

            BeginPreview(tween);
        }

        private void BeginPreview(Tween tween)
        {
            DOTweenEditorPreview.Start();
            DOTweenEditorPreview.PrepareTweenForPreview(tween, true, true, true);
            isPreviewing = true;
            EditorApplication.update += OnPreviewUpdate;
        }

        private void OnPreviewUpdate()
        {
            if (!isPreviewing) return;
            SceneView.RepaintAll();
            Repaint();
        }

        private void StopAllPreviews()
        {
            EditorApplication.update -= OnPreviewUpdate;

            if (isPreviewing)
                DOTweenEditorPreview.Stop(false, true);

            foreach (var kvp in snapshots)
            {
                if (kvp.Key != null)
                    RestoreSnapshot(kvp.Key, kvp.Value);
            }

            snapshots.Clear();
            isPreviewing = false;
            SceneView.RepaintAll();
        }

        #endregion

        #region Preview Helpers

        private Transform GetTarget(UIAnimationElement element)
        {
            if (element.targetTransform != null)
                return element.targetTransform;
            if (!string.IsNullOrEmpty(element.targetPath) && animator != null)
                return animator.transform.Find(element.targetPath);
            return null;
        }

        private TransformSnapshot TakeSnapshot(Transform target)
        {
            var rect = target as RectTransform;
            var cg = target.GetComponent<CanvasGroup>();
            return new TransformSnapshot
            {
                anchoredPosition = rect != null ? rect.anchoredPosition : Vector2.zero,
                sizeDelta = rect != null ? rect.sizeDelta : Vector2.zero,
                anchorMin = rect != null ? rect.anchorMin : Vector2.zero,
                anchorMax = rect != null ? rect.anchorMax : Vector2.one,
                offsetMin = rect != null ? rect.offsetMin : Vector2.zero,
                offsetMax = rect != null ? rect.offsetMax : Vector2.zero,
                localPosition = target.localPosition,
                localRotation = target.localRotation,
                localScale = target.localScale,
                alpha = cg != null ? cg.alpha : 1f,
                hadCanvasGroup = cg != null,
                isRect = rect != null
            };
        }

        private void RestoreSnapshot(Transform target, TransformSnapshot snap)
        {
            if (snap.isRect)
            {
                var rect = target as RectTransform;
                if (rect != null)
                {
                    rect.anchorMin = snap.anchorMin;
                    rect.anchorMax = snap.anchorMax;
                    rect.anchoredPosition = snap.anchoredPosition;
                    rect.sizeDelta = snap.sizeDelta;
                }
            }
            else
            {
                target.localPosition = snap.localPosition;
            }

            target.localRotation = snap.localRotation;
            target.localScale = snap.localScale;

            if (snap.hadCanvasGroup)
            {
                var cg = target.GetComponent<CanvasGroup>();
                if (cg != null) cg.alpha = snap.alpha;
            }
        }

        private void ApplyStartValues(Transform target, UIAnimationElement element)
        {
            var rect = target as RectTransform;
            switch (element.animationType)
            {
                case EditorAnimationType.Position:
                    if (rect != null)
                        rect.anchoredPosition = element.startPosition;
                    else
                        target.localPosition = element.startPosition;
                    break;
                case EditorAnimationType.Rotation:
                    target.localRotation = Quaternion.Euler(element.startRotation);
                    break;
                case EditorAnimationType.Scale:
                    target.localScale = ResolvePreviewScale(element, target, element.startScale);
                    break;
                case EditorAnimationType.Fade:
                    var cg = target.GetComponent<CanvasGroup>();
                    if (cg == null) cg = target.gameObject.AddComponent<CanvasGroup>();
                    cg.alpha = element.startAlpha;
                    break;
                case EditorAnimationType.Size:
                    if (rect != null) rect.sizeDelta = ResolvePreviewSize(element, target, element.startSize);
                    break;
                case EditorAnimationType.Anchors:
                    if (rect != null)
                    {
                        rect.anchorMin = element.startAnchorMin;
                        rect.anchorMax = element.startAnchorMax;
                    }
                    break;
                case EditorAnimationType.BezierPath:
                    Vector3 bezierStart = GetBezierStartLocalPoint(element, target);
                    if (rect != null)
                        rect.anchoredPosition = new Vector2(bezierStart.x, bezierStart.y);
                    else
                        target.localPosition = bezierStart;
                    break;
            }
        }

        private Tween CreateEditorTween(Transform target, UIAnimationElement element)
        {
            var rect = target as RectTransform;
            Tween tween = null;
            bool timingConfiguredInline = false;

            switch (element.animationType)
            {
                case EditorAnimationType.Position:
                    if (element.usePositionOffsetCurve)
                    {
                        Tween basePositionTween = rect != null
                            ? rect.DOAnchorPos(element.targetPosition, element.duration)
                            : target.DOLocalMove(element.targetPosition, element.duration);

                        float lastOffset = 0f;
                        basePositionTween.OnUpdate(() =>
                        {
                            float progress = basePositionTween.ElapsedPercentage(false);
                            float currentOffset = element.positionOffsetCurve.Evaluate(progress);
                            float deltaOffset = currentOffset - lastOffset;
                            lastOffset = currentOffset;

                            if (rect != null)
                            {
                                rect.anchoredPosition += Vector2.up * deltaOffset;
                            }
                            else
                            {
                                target.localPosition += Vector3.up * deltaOffset;
                            }
                        });

                        tween = basePositionTween;

                        if (element.useCustomCurve)
                            basePositionTween.SetEase(element.customCurve);
                        else
                            basePositionTween.SetEase(element.easeType);

                        basePositionTween.SetDelay(element.delay);
                        timingConfiguredInline = true;
                    }
                    else
                    {
                        tween = rect != null
                            ? rect.DOAnchorPos(element.targetPosition, element.duration)
                            : target.DOLocalMove(element.targetPosition, element.duration);
                    }
                    break;
                case EditorAnimationType.Rotation:
                {
                    Tween CreateRotationTween() =>
                        element.useLocalRotation || rect == null
                            ? target.DOLocalRotate(element.targetRotation, element.duration)
                            : rect.DORotate(element.targetRotation, element.duration);

                    if (element.useRotationOffsetCurve)
                    {
                        Tween baseRotationTween = CreateRotationTween();

                        float lastOffset = 0f;
                        baseRotationTween.OnUpdate(() =>
                        {
                            float progress = baseRotationTween.ElapsedPercentage(false);
                            float currentOffset = element.rotationOffsetCurve.Evaluate(progress);
                            float deltaOffset = currentOffset - lastOffset;
                            lastOffset = currentOffset;
                            target.localRotation *= Quaternion.Euler(0f, 0f, deltaOffset);
                        });

                        tween = baseRotationTween;

                        if (element.useCustomCurve)
                            baseRotationTween.SetEase(element.customCurve);
                        else
                            baseRotationTween.SetEase(element.easeType);

                        baseRotationTween.SetDelay(element.delay);
                        timingConfiguredInline = true;
                    }
                    else
                    {
                        tween = CreateRotationTween();
                    }
                    break;
                }
                case EditorAnimationType.Scale:
                    Vector3 previewTargetScale = ResolvePreviewScale(element, target, element.targetScale);
                    if (element.useScaleOffsetCurve)
                    {
                        Tween baseScaleTween = target.DOScale(previewTargetScale, element.duration);

                        float lastScaleMultiplier = 1f;
                        baseScaleTween.OnUpdate(() =>
                        {
                            float progress = baseScaleTween.ElapsedPercentage(false);
                            float currentScaleMultiplier = element.scaleOffsetCurve.Evaluate(progress);
                            float safeLast = Mathf.Approximately(lastScaleMultiplier, 0f) ? 0.0001f : lastScaleMultiplier;
                            float ratio = currentScaleMultiplier / safeLast;
                            lastScaleMultiplier = currentScaleMultiplier;
                            target.localScale *= ratio;
                        });

                        tween = baseScaleTween;

                        if (element.useCustomCurve)
                            baseScaleTween.SetEase(element.customCurve);
                        else
                            baseScaleTween.SetEase(element.easeType);

                        baseScaleTween.SetDelay(element.delay);
                        timingConfiguredInline = true;
                    }
                    else
                    {
                        tween = target.DOScale(previewTargetScale, element.duration);
                    }
                    break;
                case EditorAnimationType.Fade:
                    var cg = target.GetComponent<CanvasGroup>();
                    if (cg == null) cg = target.gameObject.AddComponent<CanvasGroup>();
                    tween = cg.DOFade(element.targetAlpha, element.duration);
                    break;
                case EditorAnimationType.Size:
                    if (rect != null) tween = rect.DOSizeDelta(ResolvePreviewSize(element, target, element.targetSize), element.duration);
                    break;
                case EditorAnimationType.Anchors:
                    if (rect != null)
                    {
                        Vector2 previewStartMin = element.useStartValues ? element.startAnchorMin : rect.anchorMin;
                        Vector2 previewStartMax = element.useStartValues ? element.startAnchorMax : rect.anchorMax;
                        Vector2 previewEndMin = element.targetAnchorMin;
                        Vector2 previewEndMax = element.targetAnchorMax;
                        tween = DOVirtual.Float(0f, 1f, element.duration, t =>
                        {
                            rect.anchorMin = Vector2.LerpUnclamped(previewStartMin, previewEndMin, t);
                            rect.anchorMax = Vector2.LerpUnclamped(previewStartMax, previewEndMax, t);
                        });
                    }
                    break;
                case EditorAnimationType.BezierPath:
                    Vector3 bezierStartPoint = GetBezierStartLocalPoint(element, target);
                    Vector3 bezierEndPoint = GetBezierEndLocalPoint(element, target);
                    tween = DOVirtual.Float(0f, 1f, element.duration, t =>
                    {
                        Vector3 bezierPoint = EvaluateBezierPoint(bezierStartPoint, bezierEndPoint, element, t);
                        if (rect != null)
                        {
                            rect.anchoredPosition = new Vector2(bezierPoint.x, bezierPoint.y);
                        }
                        else
                        {
                            target.localPosition = bezierPoint;
                        }
                    });
                    break;
            }

            if (tween != null)
            {
                if (!timingConfiguredInline)
                {
                    if (element.useCustomCurve)
                        tween.SetEase(element.customCurve);
                    else
                        tween.SetEase(element.easeType);

                    tween.SetDelay(element.delay);
                }
            }

            return tween;
        }

        /// <summary>Mirrors the runtime canvas-driven width resolution so previews match play mode
        /// (uses the canvas found above the target, e.g. the prefab stage environment canvas).</summary>
        private static float GetPreviewCanvasWidth(Transform target)
        {
            var rootRect = GetPreviewCanvasRect(target);
            return rootRect != null ? rootRect.rect.width : 0f;
        }

        private static RectTransform GetPreviewCanvasRect(Transform target)
        {
            var canvas = target != null ? target.GetComponentInParent<Canvas>() : null;
            if (canvas != null && canvas.rootCanvas.transform is RectTransform rootRect)
                return rootRect;
            return null;
        }

        private static Vector2 ResolvePreviewSize(UIAnimationElement element, Transform target, Vector2 authored)
        {
            if (!element.sizeWidthFromCanvas)
                return authored;

            var rootRect = GetPreviewCanvasRect(target);
            var rect = target as RectTransform;
            if (rootRect == null || rootRect.rect.width <= 0f || rect == null)
                return authored;

            var parentRect = rect.parent as RectTransform;
            float parentScaleX = parentRect != null ? parentRect.lossyScale.x : rect.lossyScale.x;
            if (parentScaleX <= 0f)
                return authored;

            // Mirror the runtime resolution: canvas width in the rect's parent space, with the
            // anchor-driven width backed out so stretch anchors and scaled parents still match play mode.
            float desiredWorldWidth = rootRect.rect.width * rootRect.lossyScale.x;
            float desiredWidthInParentSpace = desiredWorldWidth / parentScaleX;
            float anchorSpanX = rect.anchorMax.x - rect.anchorMin.x;
            float parentWidth = parentRect != null ? parentRect.rect.width : 0f;
            float sizeDeltaX = desiredWidthInParentSpace - parentWidth * anchorSpanX + authored.x;
            return new Vector2(sizeDeltaX, authored.y);
        }

        private static float LayoutWidthInParent(RectTransform rect)
        {
            if (rect == null || rect.rect.width <= 0f)
                return 0f;
            float parentScaleX = rect.parent is RectTransform parentRect ? parentRect.lossyScale.x : 1f;
            return rect.rect.width * parentScaleX;
        }

        private static Vector3 ResolvePreviewScale(UIAnimationElement element, Transform target, Vector3 authored)
        {
            var rect = target as RectTransform;

            // Mirror the runtime reference-width match so previews line up with play mode.
            // Widths are taken in each rect's parent space so the reference's own localScale is ignored.
            if (element.scaleWidthFromReference && element.scaleWidthReference != null && rect != null)
            {
                float refWidth = LayoutWidthInParent(element.scaleWidthReference);
                float perUnitWidth = LayoutWidthInParent(rect);
                if (refWidth > 0f && perUnitWidth > 0f)
                {
                    float factor = refWidth / perUnitWidth;
                    return new Vector3(authored.x * factor, authored.y * factor, authored.z);
                }
            }

            if (!element.scaleWidthFromCanvas)
                return authored;

            float canvasWidth = GetPreviewCanvasWidth(target);
            if (canvasWidth <= 0f || rect == null || rect.rect.width <= 0f)
                return authored;

            float canvasFactor = canvasWidth / rect.rect.width;
            return new Vector3(authored.x * canvasFactor, authored.y * canvasFactor, authored.z);
        }

        private Vector3 EvaluateBezierPoint(Vector3 startPoint, Vector3 endPoint, UIAnimationElement element, float t)
        {
            float clampedT = Mathf.Clamp01(t);
            if (element.useCubicBezier)
            {
                return CalculateCubicBezierPoint(
                    clampedT,
                    startPoint,
                    element.bezierControlPoint1,
                    element.bezierControlPoint2,
                    endPoint);
            }

            return CalculateQuadraticBezierPoint(
                clampedT,
                startPoint,
                element.bezierControlPoint1,
                endPoint);
        }

        private Vector3 CalculateQuadraticBezierPoint(float t, Vector3 p0, Vector3 p1, Vector3 p2)
        {
            float u = 1f - t;
            return u * u * p0 + 2f * u * t * p1 + t * t * p2;
        }

        private Vector3 CalculateCubicBezierPoint(float t, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3)
        {
            float u = 1f - t;
            return u * u * u * p0 +
                   3f * u * u * t * p1 +
                   3f * u * t * t * p2 +
                   t * t * t * p3;
        }

        #endregion
    }
}
