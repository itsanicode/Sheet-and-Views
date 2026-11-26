AREA BATCH FOR REVIT
-By Aniket Kesari
Revit 2024 / 2025 / 2026 • Windows x64

INSTALL
Close Revit. Run AreaBatch-Setup.exe and select Install. The installer
registers all three versions for your Windows account without admin rights.
Open an editable project and choose Add-Ins > Area Batch. To remove it,
close Revit and uninstall Area Batch for Revit from Windows Installed apps.

M-101 WORKFLOW
1. Create plan views. Select the source plan and enter A-N. The default
   duplication makes independent views without detailing. Confirm Level text
   shows LEVEL 1 and use {Level} - AREA {Area}. Preview, then Apply batch.
2. Create sheets. Choose M-101 as the source. Empty sheet copies the source
   title block. The default number pattern {SheetNumber}{Area} produces
   M-101A to M-101N. The name pattern {SheetName} AREA {Area} produces
   OVERALL HVAC PLAN - LEVEL 1 AREA A through AREA N.
3. Match and place plans. Choose M-101 again and select its reference viewport.
   Preview matches such as LEVEL 1 - AREA A to M-101A. Apply places each plan
   at the reference viewport center with the same type and rotation. Different
   crops can change the plan footprint, so review the result on each sheet.
   If the selected sheet has no viewports, choose the original overall sheet
   or enable Place at each target sheet center. The sheet-center option uses
   Revit's default viewport type and rotation. When the selected sheet number
   already includes an area suffix, use a literal base in the matching field
   (for example, M-102{Area}) to match M-102A through M-102N.

Open a source view or sheet before opening the command to preselect it.
If that sheet contains exactly one plan, that plan is selected as well.
In the source selectors, type the beginning of the plan name or sheet number.

SCOPE BOXES AND DUPLICATION
Create and size scope boxes in Revit. By default each new view keeps the
scope-box setting inherited from its source. To assign existing boxes during
view creation, pick them in the preview rows or enter a name pattern such as
AREA {Area} when that pattern matches the scope boxes in the project.
A scope box controlled by a view template can be locked.
Other plan duplication options are With detailing and Dependent.
Sheet duplication also offers Sheet with detailing.

RENAME AND REVIEW
Choose Rename plan views or Rename / renumber sheets. Enter a current plan
name or sheet number pattern, followed by the target patterns. Use {Current}
in a target pattern to add a prefix or suffix to the current identifier.
Double-click an editable preview cell for one-off corrections. Apply checks
the edited values. Changing the setup fields clears the preview.
A batch works from one source at a time. Repeat with the next level's sources.
Existing target names or numbers are flagged during creation. Creating,
renaming, or placing a plan sets Title on Sheet to its exact View Name.
Rerun Match and place plans to update titles for plans already on the
correct sheets without moving their viewports. Plans placed on another
sheet are flagged.
Each successfully applied batch is a single Revit undo step. If a row fails
during a write, Revit rolls back the batch.

DUPLICATE SHEETS BY COUNT
Open Area Batch > Create sheets and pick the source sheet. Enable Duplicate
by count and enter 1 to 250 copies. Select Empty sheet, Sheet detailing, or
one of the With views options (without view detailing, with view detailing,
or as dependent). Revit controls whether the source supports the selected
duplication option. The default number pattern {SheetNumber}-{Copy} yields
P-100-1, P-100-2, and so on. Review or edit the rows in Preview, then Apply.
Turn off Duplicate by count to generate sheets by area.

BULK RENAME
Open Add-Ins > Area Batch > Bulk Rename. Choose Sheet names, View names, or
Sheet numbers, use the filter to find items, and select rows with Ctrl or Shift. Fill in Prefix,
Suffix, or Replace and With, then click Preview and Apply. Replace matches
case-sensitive literal text before the prefix and suffix are added. An empty
With field deletes the matched text. Clear resets the four edit fields.

Sheet name and sheet number edits affect only the selected field. Renamed
plans keep Title on Sheet in sync. Review duplicate view names, duplicate
sheet numbers, and invalid values in the preview before applying.
For existing plans, choose Title on Sheet in Bulk Rename to copy the exact
View Name into that property. No sheet matching is required. The preview
shows the current title, proposed title, and any locked values.

PLACE PLANS FROM REFERENCE
Place one plan on a sheet at the desired position. Open that sheet and
choose Add-Ins > Area Batch > Place from Reference. Choose the sample
viewport, then select the target plans and sheets. Preview the matches
before applying. Matching ignores case and treats spaces and punctuation as separators. The
whole plan name must appear in order as complete words in the sheet name.

For example, LEVEL 1 - AREA A matches PLUMBING PLAN - LEVEL 1 AREA A
on P-101A. A plan must match exactly one selected sheet, and each selected
sheet must match exactly one selected plan. The preview flags conflicts.
Placement copies the reference viewport's center, type, and rotation.
Different crop sizes can still produce different viewport outlines.

MATCH VIEW RANGE
Open Add-Ins > Area Batch > Match View Range. Choose a reference floor,
structural, or reflected ceiling plan. The preview lists other plans on
the same associated Revit level. Select targets and click Apply. The
command copies level references and offsets for Top, Cut Plane, Bottom,
and View Depth in one undo step.

The preview flags templates that control View Range, ranges Revit rejects,
and ranges shared between a primary view and its dependent views. These
targets are skipped so the batch affects only the selected plans.

CLEAN UP PLAN SHEETS
Correct one sample sheet at the target scale, then open that sheet and
choose Add-Ins > Area Batch > Clean Up Plan Sheets. Choose the sample
viewport and select target viewports. Align either the top-left corner or
the center of their plan crops to the same sheet coordinate as the sample.
The command keeps each plan's original scale and crop.

Preview reports grid shortening and viewport movement for each selected
plan. The optional margin is in millimeters on paper, measured along each
grid beyond the crop. The command only shortens straight host grids whose
two ends are already set to 2D. It skips linked grids and 3D extents.
Use active rectangular crops, matching scales and rotations, and unpinned
target viewports. Use a sample with the same title block layout as the
targets. Apply updates ready rows in one Revit undo step.

Enable Hide annotations completely outside the model crop to include
view-specific annotations owned by the target or its parent. The preview
counts annotations to hide. Items touching the crop are preserved. The
command checks that hiding is local to the target view and rolls back if
Revit propagates it to the parent or another dependent. Use Reveal Hidden
Elements to restore an annotation in the target view.

Match the sample viewport title and keep it inside the sheet is enabled by
default. After the plan is moved, the command places each visible title at
the sample's position relative to the sheet edge and shifts it inward if
the title would cross the sheet boundary. If the sample has no visible
title, the command only brings target titles inside the sheet. An oversized
title is flagged in the preview.

SCOPE BOXES TO FILLED REGIONS
Open the overall plan and choose Add-Ins > Area Batch > Scope Box Regions.
Choose the setup source view and an existing Filled Region type. The tool
preselects Project Setup-01 if it exists. Select scope boxes, edit the
labels if needed, and click Preview and Apply. Single-letter box names
default to AREA A, AREA B, and so on. Labels use the default project text
type and sit at the center of each footprint.

The command uses model coordinates to preserve scope box location, size,
and rotation. It flags boxes whose geometry cannot be read as a rectangle.
Generated regions and labels are view-specific annotations. Reruns skip a
box if either generated annotation already exists on the target plan.

BUILD FROM SOURCE
Requires the .NET 8 SDK and NSIS 3 with Unicode support. From this folder:

  dotnet build -c Release -p:RevitYear=2024
  dotnet build -c Release -p:RevitYear=2025
  dotnet build -c Release -p:RevitYear=2026
  makensis -WX Installer.nsi

The build restores version-specific Revit API reference packages through
NuGet. No Autodesk binaries are distributed in the installer.

VALIDATION
All three builds compiled and the installer was packaged. The installer is
unsigned. Live Revit behavior and Windows installation require verification
on a Revit workstation. For a smoke test, use a copy of a project and run the
three batches for A-B. Verify the two names, sheet numbers, title blocks and
viewport centers. Rerun placement to check that no new viewports are created.
