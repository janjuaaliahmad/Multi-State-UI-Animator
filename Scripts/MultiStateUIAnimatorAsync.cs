using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using DG.Tweening;
using UnityEngine;

namespace UiAnimator
{
    /// <summary>
    /// UniTask-friendly extensions for <see cref="MultiStateUIAnimator"/>. Centralizes the two
    /// callback patterns the views used to hand-roll: "play and await completion" and
    /// "play to 100% but hand control back at a percent of the duration".
    /// </summary>
    public static class MultiStateUIAnimatorAsync
    {
        /// <summary>
        /// Plays <paramref name="stateName"/> and completes when the state (including any pending
        /// follow-up elements) has finished. The sequence is linked to the animator's GameObject so
        /// DOTween kills it silently on scene unload; OnKill still resolves the task, so callers
        /// never soft-lock. A missing state logs a warning (inside the animator) and completes
        /// immediately, mirroring <see cref="MultiStateUIAnimator.PlayAnimation(string, Action)"/>.
        /// </summary>
        public static UniTask PlayAsync(this MultiStateUIAnimator animator, string stateName)
        {
            if (animator == null)
                return UniTask.CompletedTask;

            var completion = new UniTaskCompletionSource();

            // Completion must be passed INTO GetSequenceForState (not attached with .OnComplete()
            // afterwards) or it would overwrite the animator's internal pending-elements callback.
            var sequence = animator.GetSequenceForState(stateName, () => completion.TrySetResult());
            if (sequence == null)
                return UniTask.CompletedTask;

            sequence.SetLink(animator.gameObject)
                    .OnKill(() => completion.TrySetResult())
                    .Play();

            return completion.Task;
        }

        /// <summary>
        /// Plays <paramref name="stateName"/> like <see cref="PlayAsync(MultiStateUIAnimator, string)"/>, but
        /// cancelling <paramref name="token"/> kills the sequence where it is and throws
        /// <see cref="OperationCanceledException"/>.
        /// </summary>
        public static async UniTask PlayAsync(this MultiStateUIAnimator animator, string stateName, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (animator == null)
                return;

            var completion = new UniTaskCompletionSource();
            var sequence = animator.GetSequenceForState(stateName, () => completion.TrySetResult());
            if (sequence == null)
                return;

            sequence.SetLink(animator.gameObject)
                    .OnKill(() => completion.TrySetResult())
                    .Play();

            using (token.Register(() => sequence.Kill()))
                await completion.Task;

            token.ThrowIfCancellationRequested();
        }

        /// <summary>
        /// Plays <paramref name="stateName"/> to 100% but completes the returned task once
        /// <paramref name="returnAtPercent"/> (0-1) of the state's duration has elapsed, so the
        /// caller can overlap follow-up work while the animation keeps running on its own.
        /// </summary>
        public static async UniTask PlayAsync(this MultiStateUIAnimator animator, string stateName, float returnAtPercent)
        {
            if (animator == null)
                return;

            var sequence = animator.GetSequenceForState(stateName);
            if (sequence == null)
                return;

            sequence.SetLink(animator.gameObject).Play();

            float waitFor = sequence.Duration(includeLoops: false) * Mathf.Clamp01(returnAtPercent);
            if (waitFor > 0f)
                await UniTask.Delay(TimeSpan.FromSeconds(waitFor));
        }

        /// <summary>
        /// Computes the total duration of a state from its serialized data, replicating DOTween's
        /// Append/Join placement, WITHOUT building a sequence (building one snaps targets that use
        /// start values, which would visibly glitch the UI when only a measurement is needed).
        /// Returns 0 when the state does not exist or is empty.
        /// </summary>
        public static float GetStateDuration(this MultiStateUIAnimator animator, string stateName)
        {
            if (animator == null || animator.animationStates == null)
                return 0f;

            foreach (var state in animator.animationStates)
            {
                if (state == null || state.stateName != stateName)
                    continue;

                float end = 0f;         // current end of the sequence (Append inserts here)
                float lastInsert = 0f;  // where the previous element was inserted (Join inserts here)

                if (state.animationElements == null)
                    return 0f;

                foreach (var element in state.animationElements)
                {
                    // DOTween's insert time includes the delay, and a Join anchors on the previous insert.
                    float insert = (element.doesJoinAnimation ? lastInsert : end) + element.delay;
                    lastInsert = insert;
                    end = Mathf.Max(end, insert + element.duration);
                }

                return end + Mathf.Max(0f, state.startDelay);
            }

            return 0f;
        }
    }
}
