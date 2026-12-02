# CF-069 commuter catalog recovery

Elements can retire a housing period's entire room catalog while adding master
rooms. The read path recovers commuter allocations whose active temporal version
ended in the exact transaction that retired both their room and property. It maps
stable original property/room IDs to the replacement catalog. An individual
removal is excluded, and any assignment history in a later catalog supersedes the
old allocation. Student views still use Elements, not CampusFlow's saved draft.
The reviewed scope is the existing Spring 2027 migrated housing source.

The one-time command restores only Spring 2027 commuters in the existing Nelson
CampusFlow draft; no Elements assignment or charge is sent. Current native
assignments take precedence. Unrelated residential records, housing rates,
operation history and room settings are preserved. A known commuter resurrected
by the old residential fallback is moved back to the recovered commuter room.

Run `CommuterHousingRestore <production|nonprod> preview <private-directory>`
against the matching App Service environment. Review the summary/hash, then use
`apply <private-directory> <reviewed-hash>`. Deploy the matching reader first.
The command rejects active work, unapplied staff edits, changed previews and a
recorded prior restoration. Apply locks the one workspace, writes a private
backup, verifies readback and commits atomically. No schema change is required.
Evidence/backups contain student information and must stay private, outside Git.
Do not retry an uncertain apply; inspect the marker and preserved backup.
