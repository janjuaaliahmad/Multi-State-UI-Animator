using UnityEngine;
using UnityEngine.UI;
using UiAnimator;

/// <summary>
/// Demo driver: one tile per <see cref="EditorAnimationType"/>. Play All runs every
/// tile once. Loop All repeats that until Stop.
/// </summary>
public class MultiStateUIAnimatorDemo : MonoBehaviour
{
    [SerializeField] private MultiStateUIAnimator[] _animators;
    [SerializeField] private Button[] _replayButtons;
    [SerializeField] private Button _playAllButton;
    [SerializeField] private Button _loopAllButton;
    [SerializeField] private Button _stopButton;

    private bool _loopAll;
    private int _playingCount;
    private int _batchId;

    private void Start()
    {
        if (_replayButtons != null)
        {
            for (int i = 0; i < _replayButtons.Length; i++)
            {
                if (_replayButtons[i] == null)
                    continue;

                int captured = i;
                _replayButtons[i].onClick.AddListener(() => PlayIndex(captured));
            }
        }

        if (_playAllButton != null)
            _playAllButton.onClick.AddListener(PlayAll);
        if (_loopAllButton != null)
            _loopAllButton.onClick.AddListener(LoopAll);
        if (_stopButton != null)
            _stopButton.onClick.AddListener(Stop);

        PlayAll();
    }

    public void PlayAll()
    {
        _loopAll = false;
        StartBatch();
    }

    public void LoopAll()
    {
        _loopAll = true;
        StartBatch();
    }

    public void Stop()
    {
        _loopAll = false;
        _playingCount = 0;
        _batchId++;
        StopAllTiles();
    }

    public void PlayIndex(int index)
    {
        _loopAll = false;
        _playingCount = 0;
        _batchId++;
        if (_animators == null || index < 0 || index >= _animators.Length)
            return;

        StopAllTiles();
        PlayAnimator(_animators[index], null);
    }

    private void StartBatch()
    {
        if (_animators == null || _animators.Length == 0)
            return;

        StopAllTiles();
        _playingCount = 0;
        _batchId++;
        int batchId = _batchId;
        for (int i = 0; i < _animators.Length; i++)
        {
            if (_animators[i] == null)
                continue;

            _playingCount++;
            PlayAnimator(_animators[i], () => OnTileComplete(batchId));
        }

        if (_playingCount == 0 && _loopAll)
            StartBatch();
    }

    private void PlayAnimator(MultiStateUIAnimator animator, System.Action onComplete)
    {
        if (animator == null)
        {
            onComplete?.Invoke();
            return;
        }

        animator.StopAllAnimations();
        animator.PlayAnimation("Play", onComplete);
    }

    private void OnTileComplete(int batchId)
    {
        if (!_loopAll || batchId != _batchId)
            return;

        _playingCount--;
        if (_playingCount > 0)
            return;

        StartBatch();
    }

    private void StopAllTiles()
    {
        if (_animators == null)
            return;

        for (int i = 0; i < _animators.Length; i++)
        {
            if (_animators[i] != null)
                _animators[i].StopAllAnimations();
        }
    }
}
