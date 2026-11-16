# Multi-State UI Animator

**Repository name:** `multi-state-ui-animator`

**Title:** Multi-State UI Animator

**Description:** DOTween UI animator for Unity with named states for position, rotation, scale, fade, size, anchors, and bezier paths, plus an inspector preview.

Open `Assets/MultiStateUIAnimator/Scenes/Demo.unity` and press **Play**. Each tile is one animation type.

- **Play All** — play every tile once
- **Loop All** — repeat Play All until you hit Stop
- **Stop** — kill every tile and cancel Loop All
- **Replay** on a tile — play that type once

## Animation types

Every `EditorAnimationType` is on a looping tile in the demo.

| Type | What it tweens | Demo tile |
|---|---|---|
| **Position** | `RectTransform.anchoredPosition` (or local position) | Slides left and right |
| **Rotation** | Local euler rotation (`useLocalRotation`) | Wobbles on Z |
| **Scale** | `localScale` | Pulses up and down |
| **Fade** | `CanvasGroup.alpha` | Fades out and back in |
| **BezierPath** | Position along a quadratic bezier (`startPosition` → control → `targetPosition`) | Arcs over and back |
| **Size** | `RectTransform.sizeDelta` | Grows and shrinks |
| **Anchors** | `anchorMin` / `anchorMax` (size and offset stay put) | Expands and contracts in its frame |

Author these on `UIAnimationElement.animationType`. Optional extras: start values, join vs append, delay, DOTween ease or a custom curve, offset curves (position / scale / rotation), canvas-relative size/scale, cubic bezier.

## What's in this folder

| Path | Role |
|---|---|
| `Scripts/MultiStateUIAnimator.cs` | Runtime animator (`UiAnimator.MultiStateUIAnimator`) |
| `Scripts/MultiStateUIAnimatorAsync.cs` | UniTask helpers (`PlayAsync`) |
| `Scripts/MultiStateUIAnimatorDemo.cs` | Demo: Play All, Loop All, Stop, per-tile Replay |
| `Editor/MultiStateUIAnimatorEditor.cs` | Inspector, preview, copy/paste states |
| `Scenes/Demo.unity` | One tile per animation type |

## Dependencies

- **DOTween** (runtime + `DG.DOTweenEditor` for the inspector preview)
- **UniTask** (only for `MultiStateUIAnimatorAsync`)

## Use it

1. Add `MultiStateUIAnimator` (`UiAnimator`) to a UI object.
2. Add states in the inspector. Each element picks a type from the table above.
3. Call `PlayAnimation("StateName")` or `PlayAsync("StateName")`.
4. `StopAnimation` / `StopAllAnimations` kill looping states.
