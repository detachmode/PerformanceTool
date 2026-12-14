# 0092. Named parameter sections and shared form controls

- Status: Implemented
- Date: 2026-12-14

## What
`Display(GroupName = "...")` groups sibling parameters visually. The generated editor renders each
section where its first member appears, after filtering on `[Advanced]`. The optional `x-group`
schema property carries the label to remote editors. Nested objects keep their own JSON structure.

`TimeSpan?` accepts a blank value for null. A duration is stored in the invariant TimeSpan format.
Shared CSS sets the field and menu radii and the select arrow. Browsers supporting `base-select`
with a fine pointer also use a styled option list.

## Why
A section heading should be editable without breaking scenario code or saved presets. Clearing a timeout
must preserve the difference between a service default and zero. Shared styling keeps the generated
editor and workspace controls consistent while preserving keyboard selection and native touch pickers.

## Consequences
The same group name in the main and advanced areas creates one section in each. Browsers without
customizable selects keep their platform option list. Forced colors use the system dropdown arrow.
