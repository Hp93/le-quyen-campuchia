# SQLite migrations

`0001-pause-event-collection.sql` upgrades the released schema that contains
`CollectionCycle` on both `Events` and `PaymentRequests`. It requires SQLite
3.37 or later and starts from `PRAGMA user_version = 0`. A fresh database
created from the current schema already has the new table definitions.

## Apply migration 0001

1. Stop the app and locate its existing `campuchia.db`. On Synology the file
   is in the host folder mounted at `/data`. Use a SQLite tool that can access
   that folder.
2. From the repository root, set `db` to the actual live file and `backup` to
   a new backup path in a separate directory. With the app still stopped,
   run the following commands in a POSIX shell.

   ```sh
   db=/absolute/path/to/campuchia.db
   backup=/absolute/path/to/campuchia-before-0001.db
   test -f "$db" && test ! -e "$backup" &&
     sqlite3 -bail "$db" ".backup '$backup'" &&
     sqlite3 -bail "$db" ".read src/Database/migrations/0001-pause-event-collection.sql"
   ```

3. Run the following verification. Expect `1`, then `ok`, with no rows
   from the foreign-key check. Start the new app version after verification.

   ```sh
   sqlite3 -bail "$db" 'PRAGMA user_version; PRAGMA integrity_check; PRAGMA foreign_key_check;'
   ```

Keep the backup and the previous app image together. To roll back after a
successful upgrade, stop the app and restore the backup with the previous
image. Preserve the upgraded database separately if it contains writes made
after the upgrade.

## Add future migrations

Keep numbered, immutable SQL files here. For each schema change, update
`Schema.sql` and the schema documentation in the same change. Add the next
numbered script, record its expected starting version, and set
`PRAGMA user_version` to its new version inside the same transaction. Test
the upgrade against the preceding release with representative data, as well
as fresh database creation.

For automation, add a dedicated deployment command that checks the database
version, applies pending scripts in numeric order and exits on failure before
the app starts. Stamp fresh databases with the current version during creation.
Until that command exists, use the release's documented starting schema and
run each required script once during deployment.
