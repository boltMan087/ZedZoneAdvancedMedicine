# Medical inventory icons

![Original medical pixel art](medical-icons.png)

Ten original 32×32 RGBA PNGs in `data/sprites`, one per custom item ID.
Transparent margins, hard pixel edges, muted material colors and upper-left
highlights. The preview shows 3× and native size on a dark background.

| ID | Silhouette |
| --- | --- |
| 777001 | Military tourniquet, buckle, windlass and red pull tab |
| 777002 | Rolled SAM splint, orange foam and gray metal backing |
| 777003 | Orange AI-2 hard case |
| 777004 | Olive army medical bag, handle and straps |
| 777005 | Morphine injector with protective cap |
| 777006 | Cloth loop with wooden windlass |
| 777007 | Two wooden splints tied with cloth and cord |
| 777008 | Cloth medical bundle with herbs |
| 777009 | Reinforced medical bundle with extra supplies |
| 777010 | Folded hemostatic dressing with olive bindings |

Drawn from original pixel coordinates; no copied game pixels or external generation
service. The installed game's bandage, first aid kit and pill icons were inspected
privately for size, contrast and materials. Vanilla item 221 keeps its original icon.

Regenerate with `powershell -NoProfile -ExecutionPolicy Bypass -File .tools/generate-sprites.ps1`.
Requires the project-local Python environment with Pillow.
Source: `.tools/draw-medical-icons.py`.

The existing project embeds and deploys `data/**/*.png`; `MedItems` registers
both Main and Icon slots with point filtering and 32 pixels/unit.
Disk overrides take precedence over embedded resources. Restart after deploying.
