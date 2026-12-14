# 0083. Workspace navigation and expanded scenario cards

- Status: Accepted. History restriction superseded by 0090.
- Date: 2026-12-12

## What
The workspace sidebar groups Runs and Compare, then Plans, Scripts and Environments.
The expanded sidebar and drawer offer up to three recent stored results, newest first.
Plan names and local start times distinguish repeated runs. These shortcuts follow the
same active-run restriction as the history table. Settings sits at the bottom. On phones, small screens and desktops with the assistant
open, the same navigation opens in a drawer. The fixed header has breadcrumbs
and a link to the running or paused run. Experimental contains 3D Views.

RunLayout groups Overview, Calls, Logs and Runtime data. RunNavigation places
Pause, Resume, Stop and Export beside the tabs. The overview shows live metrics
with links to filtered logs. The run breadcrumb shows the name and local start time
from the snapshot. On phones the Calls heading opens the searchable endpoint list
in a sheet so the run tabs remain the only navigation row. Choosing All endpoints
returns to the comparison. Desktop keeps the endpoint list alongside the chart.

Runs highlights the active run or latest result above the history table. Compare
uses two stored summaries. Plans reuses the loaded plan and presets. New run opens
that page without starting a test or clearing the draft.

Plan and overview cards share the scenario title, headline metric, bar and numbered step styling.
In Plans the bar shows the scenario's share of the configured rate. The card uses field labels,
while the full parameter inspector retains the original keys.

Desktop workspace pages share a title scale, compact controls and shaded icons.
Rounded rectangles identify actions, pills identify filters and status. Run tabs hide their
icons at widths up to 960px to leave room for labels. Lavender marks the selected item
in inspection lists as it does in the Dock. Outcome colors keep their meaning.

## Why
The user chose the structure from the standalone HTML demo. Grouping setup separately
keeps investigation in the selected run. The selected scenario expands across the
overview grid so the Dock, steps, bee list and inspector have room.

## Consequences
Supersedes the bottom player in 0027 and the navigation and separate scenario page in 0059. Overview owns both
/overview and /scenario/{number}. The query string continues to carry the selected
bee, filters and phone sheet. Server history can be compared during a run, but opening
a stored run waits until the active run ends because the run source switches polling
when it loads history. Simulation has no stored results.
