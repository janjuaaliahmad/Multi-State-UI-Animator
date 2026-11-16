using System.Collections.Generic;
using UnityEngine;
using DG.Tweening;
using System;

namespace UiAnimator
{
    
        public enum EditorAnimationType
    {
        Position,
        Rotation,
        Scale,
        Fade,
        BezierPath,
        // Appended at the end so existing serialized states keep their int values.
        Size,
        // Anchors: tweens a RectTransform's anchorMin/anchorMax (e.g. a responsive 50/50 -> full
        // screen expand). Appended so existing serialized states keep their int values.
        Anchors
    }
    /// <summary>
    /// Manages multiple animation states for UI elements with support for sequence injection
    /// </summary>
    public class MultiStateUIAnimator : MonoBehaviour
    {
        #region Fields & Properties

        [SerializeField] public List<SerializableAnimationState> animationStates = new List<SerializableAnimationState>();

        private Dictionary<string, SerializableAnimationState> stateCache = new Dictionary<string, SerializableAnimationState>();
        private bool isCacheBuilt = false;

        private Dictionary<string, List<UIAnimationElement>> _pendingElements = new Dictionary<string, List<UIAnimationElement>>();

        // Sequences built per state, so looping states can be stopped by name.
        private readonly Dictionary<string, List<Sequence>> _activeSequences = new Dictionary<string, List<Sequence>>();

        // Delegates for sequence injection
        public delegate Sequence SequenceInjectionDelegate();
        public delegate void SequenceInjectionCallback(Sequence mainSequence, Sequence beforeSequence, Sequence afterSequence);

        #endregion

        #region Unity Lifecycle

        private void Awake()
        {
            BuildStateCache();
        }

        #endregion

        #region Public API

        /// <summary>
        /// Play animation by state name (simple version)
        /// </summary>
        public void PlayAnimation(string stateName, System.Action onComplete = null)
        {
            var state = GetAnimationState(stateName);
            if (state != null)
            {
                var sequence = CreateBasicSequence(state, onComplete);
                sequence.Play();
            }
            else
            {
                onComplete?.Invoke();
            }
        }

        /// <summary>
        /// Play animation by state name after an initial delay. Start values are applied
        /// immediately (elements snap to their authored start pose during the wait) and the
        /// whole sequence begins once the delay elapses. Useful for offsetting one state
        /// against another animator's state (e.g. "start at 80% of that outro").
        /// </summary>
        public void PlayAnimation(string stateName, float startDelay, System.Action onComplete = null)
        {
            var state = GetAnimationState(stateName);
            if (state == null)
            {
                onComplete?.Invoke();
                return;
            }

            var sequence = CreateBasicSequence(state, onComplete);
            if (startDelay > 0f)
                sequence.PrependInterval(startDelay);
            sequence.Play();
        }

        /// <summary>
        /// Total authored length of a state in seconds (delays + durations, respecting
        /// Append/Join composition). Returns 0 if the state is missing or empty.
        /// </summary>
        public float GetStateDuration(string stateName)
        {
            var state = GetAnimationState(stateName);
            if (state == null || state.animationElements == null)
                return 0f;

            float appendEnd = 0f;   // sequence duration so far = where the next appended element starts
            float lastStart = 0f;   // where the previous element started, delay included (join anchor)
            float total = 0f;
            foreach (var element in state.animationElements)
            {
                if (element == null) continue;
                // DOTween inserts a joined tween at the previous tween's start, and that start already
                // includes the previous tween's delay; so delays accumulate along a chain of joins.
                float start = (element.doesJoinAnimation ? lastStart : appendEnd) + element.delay;
                float end = start + element.duration;
                lastStart = start;
                // A joined element that runs longer than the appended one still extends the
                // sequence, so the next appended element must start after it. Track the max end.
                appendEnd = Mathf.Max(appendEnd, end);
                total = Mathf.Max(total, end);
            }
            return total + Mathf.Max(0f, state.startDelay);
        }

        /// <summary>
        /// Play animation with sequence injection support
        /// </summary>
        public void PlayAnimation(string stateName, SequenceInjectionDelegate sequenceInjection, System.Action onComplete = null)
        {
            var state = GetAnimationState(stateName);
            if (state != null)
            {
                var sequence = CreateSequenceWithInjection(state, sequenceInjection, onComplete);
                sequence.Play();
            }
            else
            {
                onComplete?.Invoke();
            }
        }

        /// <summary>
        /// Play animation with advanced sequence injection callback
        /// </summary>
        public void PlayAnimation(string stateName, SequenceInjectionCallback injectionCallback, System.Action onComplete = null)
        {
            var state = GetAnimationState(stateName);
            if (state != null)
            {
                var sequence = CreateSequenceWithAdvancedInjection(state, injectionCallback, onComplete);
                sequence.Play();
            }
            else
            {
                onComplete?.Invoke();
            }
        }

        /// <summary>
        /// Gets a sequence for a specific animation state without playing it
        /// </summary>
        public Sequence GetSequenceForState(string stateName, System.Action onComplete = null)
        {
            var state = GetAnimationState(stateName);
            if (state != null)
            {
                return CreateBasicSequence(state, onComplete);
            }

            Debug.LogWarning($"Animation state '{stateName}' not found in {gameObject.name}");
            return null;
        }

        /// <summary>
        /// Clones elements matching templateTarget from the last N states and stores them
        /// as pending. When the current animation for that state completes, the pending
        /// elements are played as a follow-up sequence before firing onComplete.
        /// </summary>
        public void AddPendingElements(int stateCount, Transform templateTarget, Transform newTarget)
        {
            if (animationStates.Count < stateCount) return;

            int startIndex = animationStates.Count - stateCount;
            for (int i = 0; i < stateCount; i++)
            {
                var state = animationStates[startIndex + i];
                if (string.IsNullOrEmpty(state.stateName)) continue;

                if (!_pendingElements.ContainsKey(state.stateName))
                    _pendingElements[state.stateName] = new List<UIAnimationElement>();

                foreach (var element in state.animationElements)
                {
                    if (element.targetTransform == templateTarget)
                    {
                        _pendingElements[state.stateName].Add(element.Clone(newTarget));
                    }
                }
            }
        }

        /// <summary>
        /// Registers pending clones for a single named state only. Use for targets that share the
        /// template's reveal but have their own lifecycle afterwards (e.g. the Head Start logo, which
        /// is handed off/celebrated and must not inherit the strip icons' exit states).
        /// </summary>
        public void AddPendingElements(string stateName, Transform templateTarget, Transform newTarget)
        {
            if (string.IsNullOrEmpty(stateName) || templateTarget == null || newTarget == null)
                return;

            var state = GetAnimationState(stateName);
            if (state == null || string.IsNullOrEmpty(state.stateName)) return;

            if (!_pendingElements.ContainsKey(state.stateName))
                _pendingElements[state.stateName] = new List<UIAnimationElement>();

            foreach (var element in state.animationElements)
            {
                if (element == null) continue;
                if (element.targetTransform == templateTarget)
                {
                    _pendingElements[state.stateName].Add(element.Clone(newTarget));
                }
            }
        }

        /// <summary>
        /// Applies <paramref name="stateName"/> instantly (start values, then every element at its end value)
        /// without leaving a tween running. Handy for a "reset pose" state made of zero-duration elements.
        /// </summary>
        public void JumpToEnd(string stateName)
        {
            var state = GetAnimationState(stateName);
            if (state == null)
                return;

            CreateBasicSequence(state).Complete(true);
        }

        /// <summary>
        /// Kills every running sequence of <paramref name="stateName"/> (e.g. a looping idle). Targets stay
        /// where the kill leaves them unless <paramref name="complete"/> jumps them to the end first.
        /// </summary>
        public void StopAnimation(string stateName, bool complete = false)
        {
            if (string.IsNullOrEmpty(stateName) || !_activeSequences.TryGetValue(stateName, out var sequences))
                return;

            for (int i = 0; i < sequences.Count; i++)
            {
                if (sequences[i] != null && sequences[i].IsActive())
                    sequences[i].Kill(complete);
            }

            sequences.Clear();
        }

        /// <summary>Kills every running sequence started by this animator.</summary>
        public void StopAllAnimations()
        {
            foreach (var stateName in new List<string>(_activeSequences.Keys))
                StopAnimation(stateName);
        }

        /// <summary>
        /// Legacy method for backward compatibility
        /// </summary>
        public void PlayAnimationOld(string stateName, System.Action onComplete = null)
        {
            var state = GetAnimationState(stateName);
            if (state != null)
            {
                PlayIndependentElements(state, onComplete);
            }
            else
            {
                onComplete?.Invoke();
            }
        }

        public void PlayAnimation(string stateName)
        {
            var state = GetAnimationState(stateName);
            if (state != null)
            {
                PlayIndependentElements(state);
            }
        } 

        #endregion

        #region Private Helper Methods

        /// <summary>
        /// Gets animation state by name, handles caching
        /// </summary>
        private SerializableAnimationState GetAnimationState(string stateName)
        {
            if (!isCacheBuilt) BuildStateCache();

            if (stateCache.TryGetValue(stateName, out var state))
            {
                return state;
            }

            Debug.LogWarning($"Animation state '{stateName}' not found in {gameObject.name}");
            return null;
        }

        /// <summary>
        /// Builds cache of animation states for fast lookup
        /// </summary>
        private void BuildStateCache()
        {
            stateCache.Clear();
            if (animationStates != null)
            {
                foreach (var state in animationStates)
                {
                    if (!string.IsNullOrEmpty(state.stateName))
                    {
                        stateCache[state.stateName] = state;
                    }
                }
            }
            isCacheBuilt = true;
        }

        /// <summary>
        /// Creates a basic sequence from animation state
        /// </summary>
        private Sequence CreateBasicSequence(SerializableAnimationState state, System.Action onComplete = null)
        {
            if (IsStateEmpty(state))
            {
                return CreateEmptySequence(onComplete);
            }

            InitializeStartValues(state);
            var sequence = DOTween.Sequence();

            foreach (var element in state.animationElements)
            {
                AddElementToSequence(sequence, element);
            }

            string stateName = state.stateName;
            sequence.OnComplete(() => PlayPendingOrComplete(stateName, onComplete));

            ApplyStateLooping(sequence, state);
            TrackSequence(stateName, sequence);

            // Tie the tween to this animator: when the GameObject (and its owning view) is destroyed
            // DOTween kills the sequence, cancelling its OnComplete without affecting normal completion.
            sequence.SetLink(gameObject);
            return sequence;
        }

        private static void ApplyStateLooping(Sequence sequence, SerializableAnimationState state)
        {
            if (state.loops < 0 || state.loops > 1)
                sequence.SetLoops(state.loops, state.loopType);

            // Not prepended as an interval, so it only delays the first loop.
            if (state.startDelay > 0f)
                sequence.SetDelay(state.startDelay, false);
        }

        private void TrackSequence(string stateName, Sequence sequence)
        {
            if (string.IsNullOrEmpty(stateName))
                return;

            if (!_activeSequences.TryGetValue(stateName, out var sequences))
            {
                sequences = new List<Sequence>();
                _activeSequences[stateName] = sequences;
            }

            sequences.RemoveAll(s => s == null || !s.IsActive());
            sequences.Add(sequence);
        }

        private void PlayPendingOrComplete(string stateName, System.Action onComplete)
        {
            if (!string.IsNullOrEmpty(stateName) &&
                _pendingElements.TryGetValue(stateName, out var pending) &&
                pending.Count > 0)
            {
                var pendingState = new SerializableAnimationState
                {
                    stateName = null,
                    animationElements = new List<UIAnimationElement>(pending)
                };
                pending.Clear();

                InitializeStartValues(pendingState);
                var pendingSequence = DOTween.Sequence();

                foreach (var element in pendingState.animationElements)
                {
                    AddElementToSequence(pendingSequence, element);
                }

                pendingSequence.OnComplete(() => onComplete?.Invoke());
                pendingSequence.SetLink(gameObject);
                pendingSequence.Play();
            }
            else
            {
                onComplete?.Invoke();
            }
        }

        /// <summary>
        /// Creates sequence with simple injection support
        /// </summary>
        private Sequence CreateSequenceWithInjection(SerializableAnimationState state, SequenceInjectionDelegate sequenceInjection, System.Action onComplete = null)
        {
            if (IsStateEmpty(state))
            {
                return CreateEmptySequence(onComplete);
            }

            InitializeStartValues(state);

            var mainSequence = DOTween.Sequence();
            var beforeSequence = DOTween.Sequence();
            var afterSequence = DOTween.Sequence();

            var currentSequence = beforeSequence;
            bool injectionInserted = false;

            foreach (var element in state.animationElements)
            {
                AddElementToSequence(currentSequence, element);

                if (element.injectSequenceAfter && !injectionInserted && sequenceInjection != null)
                {
                    // Add sequences in order: before -> injected -> after
                    mainSequence.Append(beforeSequence);

                    var injectedSequence = sequenceInjection.Invoke();
                    if (injectedSequence != null)
                    {
                        mainSequence.Append(injectedSequence);
                    }

                    currentSequence = afterSequence;
                    injectionInserted = true;
                }
            }

            // Add the final sequence (either before if no injection, or after if injection occurred)
            mainSequence.Append(injectionInserted ? afterSequence : beforeSequence);

            if (onComplete != null)
            {
                mainSequence.OnComplete(() => onComplete.Invoke());
            }

            mainSequence.SetLink(gameObject);
            return mainSequence;
        }

        /// <summary>
        /// Creates sequence with advanced injection callback
        /// </summary>
        private Sequence CreateSequenceWithAdvancedInjection(SerializableAnimationState state, SequenceInjectionCallback injectionCallback, System.Action onComplete = null)
        {
            if (IsStateEmpty(state))
            {
                return CreateEmptySequence(onComplete);
            }

            InitializeStartValues(state);

            var mainSequence = DOTween.Sequence();
            var beforeSequence = DOTween.Sequence();
            var afterSequence = DOTween.Sequence();

            // Let callback configure the main sequence structure
            injectionCallback?.Invoke(mainSequence, beforeSequence, afterSequence);

            var currentSequence = beforeSequence;
            bool switchedToAfter = false;

            foreach (var element in state.animationElements)
            {
                AddElementToSequence(currentSequence, element);

                if (element.injectSequenceAfter && !switchedToAfter)
                {
                    currentSequence = afterSequence;
                    switchedToAfter = true;
                }
            }

            if (onComplete != null)
            {
                mainSequence.OnComplete(() => onComplete.Invoke());
            }

            mainSequence.SetLink(gameObject);
            return mainSequence;
        }

        /// <summary>
        /// Legacy method: plays elements independently (not in sequence)
        /// </summary>
        private void PlayIndependentElements(SerializableAnimationState state, System.Action onComplete = null)
        {
            if (IsStateEmpty(state))
            {
                onComplete?.Invoke();
                return;
            }

            InitializeStartValues(state);

            int completedElements = 0;
            int totalElements = state.animationElements.Count;

            foreach (var element in state.animationElements)
            {
                var target = GetTargetTransform(element);
                var elementTween = target != null ? CreateAnimationTween(target, element) : null;
                if (elementTween == null)
                {
                    completedElements++;
                    if (completedElements >= totalElements)
                        onComplete?.Invoke();
                    continue;
                }

                elementTween.OnComplete(() =>
                {
                    element.onAnimationComplete?.Invoke();
                    completedElements++;
                    if (completedElements >= totalElements)
                    {
                        onComplete?.Invoke();
                    }
                });

                elementTween.SetLink(gameObject);
                elementTween.Play(); // Play immediately, not in sequence
            }
        }

        /// <summary>
        /// Checks if animation state is empty or null
        /// </summary>
        private bool IsStateEmpty(SerializableAnimationState state)
        {
            return state?.animationElements == null || state.animationElements.Count == 0;
        }

        /// <summary>
        /// Creates an empty sequence with optional completion callback
        /// </summary>
        private Sequence CreateEmptySequence(System.Action onComplete = null)
        {
            var emptySequence = DOTween.Sequence();
            if (onComplete != null)
            {
                emptySequence.OnComplete(() => onComplete.Invoke());
            }
            emptySequence.SetLink(gameObject);
            return emptySequence;
        }

        /// <summary>
        /// Initializes start values for all elements in the state
        /// </summary>
        private void InitializeStartValues(SerializableAnimationState state)
        {
            foreach (var element in state.animationElements)
            {
                var target = GetTargetTransform(element);
                if (target != null && element.useStartValues)
                {
                    InitializeStartState(target, element);
                }
            }
        }

        /// <summary>
        /// Adds an animation element to a sequence
        /// </summary>
        private void AddElementToSequence(Sequence sequence, UIAnimationElement element)
        {
            var target = GetTargetTransform(element);
            if (target == null) return;

            var elementTween = CreateAnimationTween(target, element);
            if (elementTween == null) return;

            // Add individual element callback
            if (element.onAnimationComplete != null && element.onAnimationComplete.GetPersistentEventCount() > 0)
            {
                elementTween.OnComplete(() => element.onAnimationComplete?.Invoke());
            }

            // Add to sequence based on join setting
            if (element.doesJoinAnimation)
            {
                sequence.Join(elementTween);
            }
            else
            {
                sequence.Append(elementTween);
            }
        }

        #endregion

        #region Core Animation Methods

        /// <summary>
        /// Gets target transform from element (supports both new RectTransform and legacy string path)
        /// </summary>
        private Transform GetTargetTransform(UIAnimationElement element)
        {
            // Try RectTransform reference first (new system)
            if (element.targetTransform != null)
            {
                return element.targetTransform;
            }
            // Fallback to string path (legacy system)
            else if (!string.IsNullOrEmpty(element.targetPath))
            {
                var target = transform.Find(element.targetPath);
                if (target == null)
                {
                    Debug.LogWarning($"Target path '{element.targetPath}' not found in {gameObject.name}");
                }
                return target;
            }
            else
            {
                Debug.LogWarning($"No target specified for animation element in {gameObject.name}");
                return null;
            }
        }

        /// <summary>
        /// Initializes start state for a transform based on animation type
        /// </summary>
        private void InitializeStartState(Transform target, UIAnimationElement element)
        {
            RectTransform rect = target.GetComponent<RectTransform>();

            switch (element.animationType)
            {
                case EditorAnimationType.Position:
                    if (rect != null)
                    {
                        rect.anchoredPosition = element.startPosition;
                    }
                    else
                    {
                        target.localPosition = element.startPosition;
                    }
                    break;

                case EditorAnimationType.BezierPath:
                    Vector3 bezierStart = ResolveBezierStartPoint(target, element);
                    if (rect != null)
                    {
                        rect.anchoredPosition = new Vector2(bezierStart.x, bezierStart.y);
                    }
                    else
                    {
                        target.localPosition = bezierStart;
                    }
                    break;

                case EditorAnimationType.Rotation:
                    if (rect != null)
                    {
                        rect.localRotation = Quaternion.Euler(element.startRotation);
                    }
                    else
                    {
                        target.localRotation = Quaternion.Euler(element.startRotation);
                    }
                    break;

                case EditorAnimationType.Scale:
                    target.localScale = ResolveScale(element, target, element.startScale);
                    break;

                case EditorAnimationType.Size:
                    if (rect != null)
                        rect.sizeDelta = ResolveSize(element, rect, element.startSize);
                    break;

                case EditorAnimationType.Anchors:
                    if (rect != null)
                    {
                        // Anchor-only: anchoredPosition/sizeDelta are left untouched so the rect keeps
                        // its size + offset relative to the (moving) anchors. This drives both a
                        // 50/50 -> full-width expand and a point-anchor lift without disturbing offsets.
                        rect.anchorMin = element.startAnchorMin;
                        rect.anchorMax = element.startAnchorMax;
                    }
                    break;

                case EditorAnimationType.Fade:
                    var canvasGroup = target.GetComponent<CanvasGroup>();
                    if (canvasGroup == null)
                    {
                        canvasGroup = target.gameObject.AddComponent<CanvasGroup>();
                    }
                    canvasGroup.alpha = element.startAlpha;
                    break;
            }
        }

        /// <summary>Root canvas RectTransform above this animator, or null when none is found.</summary>
        private RectTransform GetRootCanvasRect()
        {
            var canvas = GetComponentInParent<Canvas>();
            if (canvas != null && canvas.rootCanvas.transform is RectTransform rootRect)
                return rootRect;
            return null;
        }

        /// <summary>Width of the root canvas in UI units, or 0 when no canvas is found.</summary>
        private float GetRootCanvasWidth()
        {
            var rootRect = GetRootCanvasRect();
            return rootRect != null ? rootRect.rect.width : 0f;
        }

        /// <summary>For canvas-driven Size elements, the authored width acts as an offset from the
        /// root canvas width (0 = exactly canvas width). The canvas width is resolved in the target
        /// rect's parent space and the anchor-driven width is backed out, so the resulting rect width
        /// matches the canvas even under stretch anchors or scaled parents. Falls back to the authored
        /// value when canvas sizing is disabled or no canvas/rect is available.</summary>
        private Vector2 ResolveSize(UIAnimationElement element, RectTransform rect, Vector2 authored)
        {
            if (!element.sizeWidthFromCanvas)
                return authored;

            var rootRect = GetRootCanvasRect();
            if (rootRect == null || rootRect.rect.width <= 0f || rect == null)
                return authored;

            return new Vector2(ResolveCanvasSizeDeltaX(rootRect, rect, authored.x), authored.y);
        }

        /// <summary>Returns the sizeDelta.x that makes <paramref name="rect"/> as wide as the root
        /// canvas (plus <paramref name="widthOffset"/>) measured in the rect's parent space, taking
        /// stretch anchors and hierarchy scale into account.</summary>
        private static float ResolveCanvasSizeDeltaX(RectTransform rootRect, RectTransform rect, float widthOffset)
        {
            var parentRect = rect.parent as RectTransform;
            float parentScaleX = parentRect != null ? parentRect.lossyScale.x : rect.lossyScale.x;
            if (parentScaleX <= 0f)
                return rect.sizeDelta.x;

            // Desired on-screen (world) width equals the root canvas width; express it in parent space.
            float desiredWorldWidth = rootRect.rect.width * rootRect.lossyScale.x;
            float desiredWidthInParentSpace = desiredWorldWidth / parentScaleX;

            float anchorSpanX = rect.anchorMax.x - rect.anchorMin.x;
            float parentWidth = parentRect != null ? parentRect.rect.width : 0f;
            return desiredWidthInParentSpace - parentWidth * anchorSpanX + widthOffset;
        }

        /// <summary>Layout width of a RectTransform in its parent's space (rect width * parent lossy
        /// scale). The rect's OWN localScale is intentionally excluded so a reference that is itself
        /// being scaled (e.g. mid-animation) still reports its scale-1 width.</summary>
        private static float GetLayoutWidthInParent(RectTransform rect)
        {
            if (rect == null || rect.rect.width <= 0f)
                return 0f;
            float parentScaleX = rect.parent is RectTransform parentRect ? parentRect.lossyScale.x : 1f;
            return rect.rect.width * parentScaleX;
        }

        /// <summary>For canvas-/reference-driven Scale elements, multiplies the authored x/y scale so
        /// the target spans the canvas width (scaleWidthFromCanvas) or matches a reference rect's
        /// scale-1 width (scaleWidthFromReference, higher priority) on any device.</summary>
        private Vector3 ResolveScale(UIAnimationElement element, Transform target, Vector3 authored)
        {
            var rect = target as RectTransform;

            // Reference-width match: factor = reference scale-1 width / this rect's scale-1 width.
            // Both are read live (in their parents' spaces), so the result is responsive on every
            // device and unaffected by either rect's own localScale.
            if (element.scaleWidthFromReference && element.scaleWidthReference != null && rect != null)
            {
                float refWidth = GetLayoutWidthInParent(element.scaleWidthReference);
                float perUnitWidth = GetLayoutWidthInParent(rect);
                if (refWidth > 0f && perUnitWidth > 0f)
                {
                    float factor = refWidth / perUnitWidth;
                    return new Vector3(authored.x * factor, authored.y * factor, authored.z);
                }
            }

            if (!element.scaleWidthFromCanvas)
                return authored;

            float canvasWidth = GetRootCanvasWidth();
            if (canvasWidth <= 0f || rect == null || rect.rect.width <= 0f)
                return authored;

            float canvasFactor = canvasWidth / rect.rect.width;
            return new Vector3(authored.x * canvasFactor, authored.y * canvasFactor, authored.z);
        }

        /// <summary>
        /// Creates animation tween for a specific element
        /// </summary>
        private Tween CreateAnimationTween(Transform target, UIAnimationElement element)
        {
            RectTransform rect = target.GetComponent<RectTransform>();
            Tween animationTween = null;
            bool timingConfiguredInline = false;

            // Create tween based on animation type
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

                        animationTween = basePositionTween;

                        if (element.useCustomCurve)
                            basePositionTween.SetEase(element.customCurve);
                        else
                            basePositionTween.SetEase(element.easeType);

                        basePositionTween.SetDelay(element.delay);
                        timingConfiguredInline = true;
                    }
                    else if (rect != null)
                    {
                        animationTween = rect.DOAnchorPos(element.targetPosition, element.duration);
                    }
                    else
                    {
                        animationTween = target.DOLocalMove(element.targetPosition, element.duration);
                    }
                    break;

                case EditorAnimationType.Rotation:
                {
                    // useLocalRotation: rotate on the target's local axes (DOLocalRotate).
                    // Unchecked keeps legacy behaviour: RectTransforms use world DORotate; other
                    // transforms already used local rotation.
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

                        animationTween = baseRotationTween;

                        if (element.useCustomCurve)
                            baseRotationTween.SetEase(element.customCurve);
                        else
                            baseRotationTween.SetEase(element.easeType);

                        baseRotationTween.SetDelay(element.delay);
                        timingConfiguredInline = true;
                    }
                    else
                    {
                        animationTween = CreateRotationTween();
                    }
                    break;
                }

                case EditorAnimationType.Scale:
                    Vector3 resolvedTargetScale = ResolveScale(element, target, element.targetScale);
                    if (element.useScaleOffsetCurve)
                    {
                        Tween baseScaleTween = rect != null
                            ? rect.DOScale(resolvedTargetScale, element.duration)
                            : target.DOScale(resolvedTargetScale, element.duration);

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

                        animationTween = baseScaleTween;

                        if (element.useCustomCurve)
                            baseScaleTween.SetEase(element.customCurve);
                        else
                            baseScaleTween.SetEase(element.easeType);

                        baseScaleTween.SetDelay(element.delay);
                        timingConfiguredInline = true;
                    }
                    else if (rect != null)
                    {
                        animationTween = rect.DOScale(resolvedTargetScale, element.duration);
                    }
                    else
                    {
                        animationTween = target.DOScale(resolvedTargetScale, element.duration);
                    }
                    break;

                case EditorAnimationType.BezierPath:
                    Vector3 bezierStartPoint = ResolveBezierStartPoint(target, element);
                    Vector3 bezierEndPoint = ResolveBezierEndPoint(target, element);
                    animationTween = DOVirtual.Float(0f, 1f, element.duration, t =>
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

                case EditorAnimationType.Size:
                    if (rect != null)
                    {
                        animationTween = rect.DOSizeDelta(ResolveSize(element, rect, element.targetSize), element.duration);
                    }
                    else
                    {
                        Debug.LogWarning($"Size animation requires a RectTransform on {target.name} in {gameObject.name}");
                        return null;
                    }
                    break;

                case EditorAnimationType.Anchors:
                    if (rect != null)
                    {
                        Vector2 anchorStartMin = element.useStartValues ? element.startAnchorMin : rect.anchorMin;
                        Vector2 anchorStartMax = element.useStartValues ? element.startAnchorMax : rect.anchorMax;
                        Vector2 anchorEndMin = element.targetAnchorMin;
                        Vector2 anchorEndMax = element.targetAnchorMax;
                        // Anchor-only tween: leave anchoredPosition/sizeDelta alone so the rect keeps its
                        // size + offset relative to the moving anchors (drives both the split expand and
                        // a point-anchor lift). Offsets are not overwritten.
                        animationTween = DOVirtual.Float(0f, 1f, element.duration, t =>
                        {
                            rect.anchorMin = Vector2.LerpUnclamped(anchorStartMin, anchorEndMin, t);
                            rect.anchorMax = Vector2.LerpUnclamped(anchorStartMax, anchorEndMax, t);
                        });
                    }
                    else
                    {
                        Debug.LogWarning($"Anchors animation requires a RectTransform on {target.name} in {gameObject.name}");
                        return null;
                    }
                    break;

                case EditorAnimationType.Fade:
                    var canvasGroup = target.GetComponent<CanvasGroup>();
                    if (canvasGroup == null)
                    {
                        canvasGroup = target.gameObject.AddComponent<CanvasGroup>();
                    }
                    animationTween = canvasGroup.DOFade(element.targetAlpha, element.duration);
                    break;

                default:
                    Debug.LogWarning($"Unknown animation type: {element.animationType}");
                    return null;
            }

            if (animationTween != null)
            {
                if (!timingConfiguredInline)
                {
                    // Set easing
                    if (element.useCustomCurve)
                        animationTween.SetEase(element.customCurve);
                    else
                        animationTween.SetEase(element.easeType);

                    // Set delay
                    animationTween.SetDelay(element.delay);
                }
            }

            return animationTween;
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

        private Vector3 ResolveBezierStartPoint(Transform animatedTarget, UIAnimationElement element)
        {
            if (element.bezierStartTransform != null)
            {
                return ConvertWorldPointToAnimationPoint(animatedTarget, element.bezierStartTransform.position);
            }

            if (element.useStartValues)
            {
                return element.startPosition;
            }

            var rect = animatedTarget as RectTransform;
            return rect != null
                ? new Vector3(rect.anchoredPosition.x, rect.anchoredPosition.y, 0f)
                : animatedTarget.localPosition;
        }

        private Vector3 ResolveBezierEndPoint(Transform animatedTarget, UIAnimationElement element)
        {
            if (element.bezierEndTransform != null)
            {
                return ConvertWorldPointToAnimationPoint(animatedTarget, element.bezierEndTransform.position);
            }

            return element.targetPosition;
        }

        private Vector3 ConvertWorldPointToAnimationPoint(Transform animatedTarget, Vector3 worldPoint)
        {
            var rect = animatedTarget as RectTransform;
            if (rect != null)
            {
                var parentRect = rect.parent as RectTransform;
                if (parentRect != null)
                {
                    return parentRect.InverseTransformPoint(worldPoint);
                }
            }

            if (animatedTarget.parent != null)
            {
                return animatedTarget.parent.InverseTransformPoint(worldPoint);
            }

            return animatedTarget.InverseTransformPoint(worldPoint);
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

    #region Data Classes
    
    [System.Serializable]
    public class SerializableAnimationState
    {
        public string stateName;
        [Tooltip("Author notes: what this state is for and when it plays.")]
        [TextArea(1, 4)] public string description;
        [Tooltip("0 or 1 = play once, -1 = loop until stopped (StopAnimation), >1 = that many loops.")]
        public int loops;
        public LoopType loopType = LoopType.Restart;
        [Tooltip("Seconds to wait before the first loop only; later loops start straight away.")]
        public float startDelay;
        public List<UIAnimationElement> animationElements = new List<UIAnimationElement>();

        public SerializableAnimationState Clone(string nameSuffix = " Copy")
        {
            var copy = new SerializableAnimationState
            {
                stateName = string.IsNullOrEmpty(stateName) ? "State" : stateName + nameSuffix,
                description = description,
                loops = loops,
                loopType = loopType,
                startDelay = startDelay,
                animationElements = new List<UIAnimationElement>()
            };

            if (animationElements != null)
            {
                for (int i = 0; i < animationElements.Count; i++)
                {
                    if (animationElements[i] != null)
                        copy.animationElements.Add(animationElements[i].Clone());
                }
            }

            return copy;
        }
    }

    [System.Serializable]
    public class UIAnimationElement
    {
        [Header("Target")]
        public Transform targetTransform;
        public EditorAnimationType animationType = EditorAnimationType.Position;
        
        [Header("Start Values Control")]
        public bool useStartValues = false;
        
        [Header("Start Values")]
        public Vector3 startPosition;
        public Vector3 startRotation;
        public Vector3 startScale = Vector3.one;
        public float startAlpha = 1f;
        public Vector2 startSize;
        public Vector2 startAnchorMin;
        public Vector2 startAnchorMax = Vector2.one;

        [Header("Target Values")]
        public Vector3 targetPosition;
        public Vector3 targetRotation;
        public Vector2 targetSize;
        public Vector2 targetAnchorMin;
        public Vector2 targetAnchorMax = Vector2.one;
        [Tooltip("Size elements: at play time the width (x) of Start/Target Size is treated as an " +
                 "offset from the root canvas width (0 = exactly canvas width), so width animations " +
                 "stay responsive on every device.")]
        public bool sizeWidthFromCanvas = false;
        [Tooltip("Scale elements: at play time the x/y of Start/Target Scale are multiplied by " +
                 "(root canvas width / this rect's width) so the target spans the canvas width on " +
                 "every device.")]
        public bool scaleWidthFromCanvas = false;
        [Tooltip("Scale elements: at play time the x/y of Start/Target Scale are multiplied by " +
                 "(reference rect width / this rect's width) so the target matches the reference's " +
                 "on-screen width on every device. Takes priority over scaleWidthFromCanvas.")]
        public bool scaleWidthFromReference = false;
        public RectTransform scaleWidthReference;
        [Tooltip("When true, rotation tweens use local euler (DOLocalRotate). When false, RectTransforms use world-space DORotate (legacy).")]
        public bool useLocalRotation = false;
        public Vector3 targetScale = Vector3.one;
        public float targetAlpha = 1f;

        [Header("Bezier Path")]
        public bool useCubicBezier = false;
        public Transform bezierStartTransform;
        public Transform bezierEndTransform;
        public Vector3 bezierControlPoint1;
        public Vector3 bezierControlPoint2;
        
        public float duration = 0.5f;
        public float delay;
        public bool doesJoinAnimation = false;
        public Ease easeType = Ease.OutQuad;
        
        [Header("Custom Curve")]
        public bool useCustomCurve = false;

        public AnimationCurve customCurve = AnimationCurve.EaseInOut(0, 0, 1, 1);

        [Header("Position offset Curve")]
        public bool usePositionOffsetCurve = false;
        public AnimationCurve positionOffsetCurve = AnimationCurve.EaseInOut(0, 0, 0, 0);

        [Header("Scale offset Curve")]
        public bool useScaleOffsetCurve = false;
        public AnimationCurve scaleOffsetCurve = AnimationCurve.EaseInOut(1, 1, 1, 1);
        

        [Header("Rotation offset Curve")]
        public bool useRotationOffsetCurve = false;
        public AnimationCurve rotationOffsetCurve = AnimationCurve.EaseInOut(0, 0, 0, 0);

        
        [Header("Sequence Injection")]
        public bool injectSequenceAfter = false;
        
        [Header("Events")]
        public UnityEngine.Events.UnityEvent onAnimationComplete;
        
        // Legacy support - keep for backward compatibility
        [HideInInspector]
        public string targetPath;

        public UIAnimationElement Clone(Transform newTarget = null)
        {
            var copy = new UIAnimationElement
            {
                targetTransform = newTarget ?? targetTransform,
                animationType = animationType,
                useStartValues = useStartValues,
                startPosition = startPosition,
                startRotation = startRotation,
                startScale = startScale,
                startAlpha = startAlpha,
                startSize = startSize,
                startAnchorMin = startAnchorMin,
                startAnchorMax = startAnchorMax,
                targetPosition = targetPosition,
                targetRotation = targetRotation,
                targetSize = targetSize,
                targetAnchorMin = targetAnchorMin,
                targetAnchorMax = targetAnchorMax,
                sizeWidthFromCanvas = sizeWidthFromCanvas,
                scaleWidthFromCanvas = scaleWidthFromCanvas,
                scaleWidthFromReference = scaleWidthFromReference,
                scaleWidthReference = scaleWidthReference,
                useLocalRotation = useLocalRotation,
                targetScale = targetScale,
                targetAlpha = targetAlpha,
                useCubicBezier = useCubicBezier,
                bezierStartTransform = bezierStartTransform,
                bezierEndTransform = bezierEndTransform,
                bezierControlPoint1 = bezierControlPoint1,
                bezierControlPoint2 = bezierControlPoint2,
                duration = duration,
                delay = delay,
                doesJoinAnimation = doesJoinAnimation,
                easeType = easeType,
                useCustomCurve = useCustomCurve,
                customCurve = new AnimationCurve(customCurve.keys),
                usePositionOffsetCurve = usePositionOffsetCurve,
                positionOffsetCurve = new AnimationCurve(positionOffsetCurve.keys),
                useScaleOffsetCurve = useScaleOffsetCurve,
                scaleOffsetCurve = new AnimationCurve(scaleOffsetCurve.keys),
                useRotationOffsetCurve = useRotationOffsetCurve,
                rotationOffsetCurve = new AnimationCurve(rotationOffsetCurve.keys),
                injectSequenceAfter = injectSequenceAfter,
                targetPath = targetPath
            };
            return copy;
        }
    }
    
    #endregion
}
