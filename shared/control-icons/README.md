# Shared transport vectors

These seven 24 x 24 monochrome Android VectorDrawable files are the canonical control artwork for Android and Windows. Android includes this directory as a resource source set; Windows embeds the exact same XML and renders its filled/stroked paths using native WinUI XAML geometry. There is no export step, generated twin, or SVG/font dependency.

To change an icon edit its file in res/drawable, then build both clients. Keep each icon within a 24 x 24 viewport, with white (#FFFFFFFF) fill or stroke and optionally transparent (#00000000) fill. Use absolute M/L/H/V/Q/C/Z path commands, round or flat stroke caps and round or miter joins. Do not use groups, transforms, gradients, raster images or embedded fonts. Both clients tint the shapes according to native UI state; repeat-one's numeral is also vector geometry, not a font.

The Android Auto host's own standard media controls remain host-rendered. App-owned car action icons that reference these resources use the same vectors, unchanged on Android. Brand, playlist, navigation and system-specific icons are separate assets.

Desktop smoke tests construct all seven actual embedded vectors and verify transport transitions, including the selected repeat-one artwork. Android resource compilation verifies the exact files used by its existing R.drawable references.
