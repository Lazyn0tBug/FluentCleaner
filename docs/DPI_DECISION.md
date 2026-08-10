# DPI Decision — FluentCleaner.WinForms

> **Decision**: `<ApplicationHighDpiMode>DpiUnaware</ApplicationHighDpiMode>` (set 2026-08-03, during Phase 6 CustomForm POC).
> **Status**: POC choice. Production migration path to PerMonitorV2 documented below.

## Why we made the call

CustomForm's manual-coordinate layout (`Location = new Point(24, 16)`, `Size = (220, 180)`, etc.) was being silently mangled on a 200% DPI display. Title text rendered at 40pt instead of 20pt, action buttons at the bottom of cards were clipped, and the form's content area overflowed. After three rounds of "make it taller / more padding" failed, the smoking gun was the csproj line `<ApplicationHighDpiMode>PerMonitorV2</ApplicationHighDpiMode>` — added in Phase 2 for HiDPI support, but the rest of the layout math hadn't accounted for the 2x scale.

## The three modes compared

| Mode | Form renders at | On 200% DPI display | Layout math |
|---|---|---|---|
| **DpiUnaware** (current) | Always 96 DPI, DWM upscales bitmap | Form is 940×520 logical, scaled to 1880×1040 physical — **blurry but correct** | Every Size/Location value matches what's drawn (logical pixels == code units) |
| SystemAware | System DPI at process start | Form is 1880×1040 native, sharp | Every Size/Location value still needs × DPI scale (same trap as PerMonitorV2) |
| PerMonitorV2 | Native DPI per monitor | Form is 1880×1040 native, sharp | Every Size/Location value still needs × DPI scale (same trap) |

The "all three modes need × DPI scale" half of that table is the part that's easy to get wrong. **DpiUnaware is the only mode where `Size(220, 180)` is the size you actually get on screen, regardless of system DPI.**

## What this costs us

- **Visual blurriness** on HiDPI systems. A 96 DPI form bitmap stretched to 200% by DWM is visibly fuzzier than native 200% rendering.
- **Looks small** on 4K monitors at 100% scale (because the form bitmap is 940×520 of the available 3840×2160).

Both are acceptable for a POC and for personal-use system tools; neither is acceptable for a shipping product on a corporate desktop where crispness signals quality.

## Migration path to PerMonitorV2 (for production)

The cleanest path back to PerMonitorV2 is to introduce a single `DpiHelper` that returns a `Scale` factor and use it everywhere a Size or Location is computed:

```csharp
public static class DpiHelper
{
    public static float Scale(Control c) => c.DeviceDpi / 96f;
    public static int  S(Control c, int logicalPx) => (int)(logicalPx * Scale(c));
}

// Then every "magic number" becomes:
var card = new Panel { Size = new Size(DpiHelper.S(this, 220), DpiHelper.S(this, 180)) };
```

That gets you crisp 200% rendering with **one rule**: every literal pixel passes through `DpiHelper.S()`. The form's designer-time look at 96 DPI matches the runtime look at any DPI.

A heavier alternative: WinForms's `TableLayoutPanel` does DPI scaling automatically when `AutoScaleMode = Font` or `Dpi`. But TableLayoutPanel has the nested-percent-clipping bugs we just worked around, so it's not a free upgrade.

## Verification commands

```bash
# Show the current setting
grep ApplicationHighDpiMode FluentCleaner.WinForms/FluentCleaner.WinForms.csproj
# expect: DpiUnaware

# Manual smoke test on HiDPI machine
dotnet run --project FluentCleaner.WinForms/FluentCleaner.WinForms.csproj
# expect: form 940x520 visible, slightly fuzzy on a 4K display, but layout correct
```

## Related issues filed as TODOs

- [ ] **Phase 13 (release prep)**: introduce `DpiHelper` and refactor all Forms to use it; switch csproj back to `PerMonitorV2`.
- [ ] **Test on a 100% DPI machine**: confirm `DpiUnaware` layout matches a low-DPI baseline.
- [ ] **Test on 150% DPI**: middle ground; DpiUnaware should still work but will be moderately fuzzy.
