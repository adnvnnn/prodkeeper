# ProdKeeper

Design features and forms to work across services, providers, languages and frameworks. Treat a specific use case as an example unless the user explicitly requests a dedicated integration. Keep shared workflows generic, make technology-specific settings optional, and avoid hard-coded provider defaults.

## UI conventions

- Use the project editor as the visual reference, especially the Project name field's focus outline. Reuse App.xaml styles, WorkspaceStyle, and FieldFeedback for both XAML and dynamically created controls. Match spacing, typography, corners, hover and focus states in light and dark themes.
- Give each form a clear English title. Group related inputs in one dialog. Use the shared dialog shell through ShowDialog, Edit, PromptAsync or ShowAlertAsync. Keep explicit confirmations for destructive actions and preserve unsaved inputs on cancellation. Avoid native prompts and separate pages for these workflows.
- Put persistent labels above form inputs. Keep login and filter controls compact without separate labels. Omit redundant placeholders and keep useful examples. Hide labels and errors with conditional fields.
- Use FieldError for red validation messages directly below the affected input. Clear them on correction. Keep general errors red in the form or output. Use ShowToast for action feedback and the shared status palette for success (green), failure (red), warning (orange) and stopped (gray).
- Use the hand cursor across enabled clickable surfaces, including text, icons, cards and dropdown options. Preserve the text cursor for editable inputs and the default cursor for disabled controls.
- Use the task editor's Status picker as the reference for all dropdowns, including the open list. Use WorkspaceStyle.Field for labeled pickers (13 point caption, spacing 4). Keep filters unlabeled.
- Open dropdowns directly below the field, or above when space is limited. Keep opening and closing instant, without center-out splitting or zooming.
- When fixing a UI inconsistency, check similar screens and fix the shared implementation. Build and check the affected interactions visually when possible. State what could not be verified.
