# Midna visual and animation polish

Make Midna’s existing controls feel consistent from the first click to the final result. Keep surfaces anchored to the control that opened them, show focus and progress clearly, and give common actions a predictable location across the menu bar, dock, Search, and Settings.

## Visual system

| Area | Proposed polish |
| --- | --- |
| Surfaces | Use shared spacing, corner radii, borders, and elevation for Midna-owned menus, previews, and panels. Keep Acrylic where it helps distinguish layers. Give dense menus an opaque fallback with equivalent contrast. |
| Rows and icons | Align icons, labels, keyboard shortcuts, and submenu chevrons to consistent columns. Reserve icon space for status or recognition, and align text-first rows without leaving an empty icon column across a whole menu. Make hover, selection, and keyboard focus distinguishable. |
| Bar and dock | Keep the clock and system controls anchored while app titles and tray contents change. Constrain long titles before they crowd nearby controls. Align dock indicators and preview cards to their launcher, and keep dragged items visibly tied to the insertion point. |
| Status and feedback | Use the same visual treatment for loading, empty, unavailable, and failure states across surfaces. Pair color with text or an icon for states such as Rupee completion, unavailable previews, and disabled commands. |

## Motion behavior

Use the timing ranges below as prototype values. Tune them on a lower-powered machine after the responsiveness work has stabilized layout and focus.

| Interaction | Starting behavior |
| --- | --- |
| Hover and press | Show immediate feedback. Ease any visual transition over 70–100 ms, with a fixed hit target throughout. |
| Menus and small panels | Place and size the surface before showing it. Use a 100–140 ms fade or a 4–6 DIP entrance from the anchor. Make navigation and dismissal available on the first frame. |
| Dock and window previews | Keep the resting dock footprint fixed during magnification. Fade thumbnails into stable cards, and reverse a show or hide from its current position when the pointer changes direction. |
| Search, Quick Look, and Rupee | Keep the input or preview frame steady while results arrive. Animate only the changed content, without moving the selected row or the primary action. |
| Reduced motion | Honor the Windows animation setting across WPF and WinUI. Show and hide immediately, with visible focus and status feedback throughout. |

## Existing feature flows

- **Menu bar and Control Center.** Give app commands, Midna shortcuts, and system actions predictable groupings. Keep frequent actions in stable positions and move occasional tools into one clear submenu. Use the same dismissal and focus-return behavior across Midna-owned popups. Check native Windows flyouts separately because Windows controls their contents.
- **Dock and Downloads.** Make the click, right-click, hover, and drag behaviors discoverable where they apply. Keep window cards in stable order when windows appear or close. In Downloads, keep the selected file visible while Quick Look is open and return focus to that file on dismissal.
- **Search and Quick Look.** Use the same result anatomy across apps, files, windows, and commands. Put the most relevant available shortcut beside the selected result. Open the Actions panel with the query and selection intact. Keep Quick Look anchored while paging through files, and show a useful fallback while a preview is loading or unavailable.
- **Settings and Widgets.** Let the gallery handle discovery and adding widgets. Give each placed widget one row for configuring, reordering, or removing it. Keep users on the same row after saving or closing Customize, and expose save feedback beside the control it belongs to.
- **Rupee.** Make the handoff from writing an errand to running it and reading the answer visible. Keep the prompt and attachments available while the task runs, identify which errand owns each result, and put the next available action in a stable place. Use local, reversible feedback for copying or acknowledging a result.

## Implementation order and review

1. **Start with shared states and geometry.** Apply repeatable row, focus, contrast, and placement rules to Start, app menus, and dock previews. Verify that neither asynchronous content nor animation moves a target during interaction.
2. **Apply the motion rules.** Test opening, closing, and reversing while moving quickly between triggers. Check keyboard-only use, reduced motion, high contrast, and mixed-DPI displays.
3. **Polish the feature flows.** Walk through opening a window from the dock, previewing a download, running a Search action, customizing a placed widget, and following a Rupee errand to its answer. Check that each flow preserves context and leaves focus at a predictable destination.

Design inputs include the installed Settings walkthrough and the current behavior in `MenuStyles.xaml`, `Dock.cs`, `DockWindowPreviews.cs`, `DownloadsStack.cs`, `Settings/LauncherWindow.xaml.cs`, `Settings/Pages.cs`, and `RupeeWindow.cs`. The timing ranges and visual treatments are proposals to prototype.
