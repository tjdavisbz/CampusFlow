# Meal-plan billing repair

This is a preview-first, one-time repair for Jeff List v17 items 2, 8, 9 and 10.
It uses the normal CampusFlow batching and durable tax services. It does not
remove/recreate meal assignments, approve a bill, submit payments or post a ledger.
All background workers are disabled in this utility.
The host uses the portal's service-provider setup and reads its durable tax store
before any write. Already-correct assignments are skipped; progress output is
limited to completed/total counts.

Run it on the matching Azure app with that app's existing environment settings:

```text
MealPlanBillingRepair production preview 269
MealPlanBillingRepair production preview 269 20000050629
MealPlanBillingRepair production apply 269 <reviewed-preview-sha256>
MealPlanBillingRepair production apply 269 <reviewed-preview-sha256> 20000050629
```

Use `nonprod` for nonprod. An optional final student ID limits the work to that
student. The preview hash covers the environment, term, student filter,
assignments, selected shared header and charge evidence. Changed evidence requires
a new preview. Output contains aggregate counts and the hash, not student names,
addresses, verification details or financial rows.

The preview uses reporting reads. Apply verifies existing assignments live before
changing their billing. Existing charge IDs, amounts and metadata are retained
when moving to the shared batch. Exact zero-dollar entries for zero-price catalog
assignments are removed while retaining the assignment. Missing sales tax uses
the existing one-send attempt store and exact assignment reference, so an
unconfirmed prior attempt is never blindly resent.

No Apply is implied by building or running a preview. Keep the completed preview
with the change-unit record and apply only the reviewed scope. If a later record
fails after earlier records completed, preserve the result and create a fresh
preview; do not recreate assignments or add tax manually to work around it.

## Empty native headers (Jeff items 4 and 6)

Elements may create a native housing header while processing a room assignment,
even when CampusFlow subsequently removes its temporary charge. That header has
no financial effect. Do not add zero-dollar charges merely to populate it.

For a separate cleanup window, pause staff housing/meal changes and wait for
in-progress jobs to finish. Then use:

```text
MealPlanBillingRepair production preview empty-native-batches
MealPlanBillingRepair production apply empty-native-batches <reviewed-preview-sha256>
```

This selects only integration-owned Student Life headers with the exact native
housing or meal-plan comment. Both reporting and the live billing UI API must
confirm that each header has **no entries**. Shared CampusFlow headers and any
populated header are excluded, including headers with only zero-dollar entries.
The supported Elements UI deletion endpoint is used once and read back. Never
schedule this cleanup inside assignment requests: another request may be about
to populate a currently empty header. A cleanup failure does not alter the
housing draft or trigger an assignment retry.

Jeff already deleted the reported December 2 batch. This tool does not recreate
it. Inspect any other historical populated zero-charge batch separately rather
than treating a zero total as proof that every entry is disposable.
