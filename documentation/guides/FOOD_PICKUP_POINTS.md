# Pickup points and Admin corrections

Points is an optional food-pickup selection method. Only registered participants who are active and included in Admin's eligibility list enter the selection. The highest score has priority; tied candidates are chosen randomly. The selected collector resets to zero, while every other eligible participant gains one point. These scores are scheduling history, not financial penalties.

## Correct a score

1. Sign in as an **Admin** and open **Food pickup rotation** (`/AdminFoodPickup`).
2. With **Points System** saved as the method, scroll to **Correct points**. Its account list is paginated independently from eligibility and history.
3. Click **Edit** beside the account. Review the name, username and current score.
4. Enter the **new total score**, a whole number between `0` and `1,000,000`. Enter a reason, up to 500 characters, then click **Save correction**.
5. Check **Points History** on the same Admin page. The entry records the affected account, score before/after, correcting Admin, reason and time.

Example: if the current score is `2` but an incident erased one participation point, set the new score to `3`. Entering `1` would set the total to `1`; it does not add one.

Moderator and Member accounts cannot open or submit corrections. The POST requires antiforgery and also checks the actor's current persisted Admin role. If another transaction or Admin changes the balance while the form is open, the old form is rejected. Use **Reload score**, review the current value and submit again. Resubmitting a completed change cannot apply it twice; saving an unchanged score records no additional correction.

## What a correction changes

The correction is an absolute balance checkpoint at the time it is saved. Later transactions continue to add one or reset the collector to zero normally. Older round deletion/replay does not erase this independent checkpoint. Repeated split saves with an unchanged roster/winner remain no-ops; a later effective reconciliation/reroll is replayed in its effective-time position. Corrections never redraw already selected collectors, change the pickup method, edit pickup counts or alter any bill amount.

Current dashboard scores, Admin scores and report/Excel **Current points (all history)** use the same corrected ledger. Manual correction reasons/history are visible in the Admin's global point history. Transaction-scoped member/report/Excel audit entries remain limited to those transactions and do not include unrelated manual corrections. Existing method-separated pickup histories remain intact.

Changing an account's score does not reconstruct an erased split or pickup assignment. Restore/re-enter the affected transaction separately if that is also needed, then review the resulting score before applying a correction.

## Implementation and upgrades

`IFoodPickupPointsService.SetBalanceAsync` writes a single immutable `ManualAdjustment` entry in the existing `FoodPickupPointAudits` table, with a null transaction ID. `GetBalancesAsync` merges those checkpoints with effective `FoodPickupPointRounds` in UTC order, in memory for SQLite compatibility. No new database columns, account reset or deployment configuration are required. Backups already include the ledger.

Endpoints: Admin-only `GET /AdminFoodPickup/AdjustPoints?userId=...` and antiforgery-protected `POST /AdminFoodPickup/AdjustPoints`. The reason and target display names render as encoded text. UI and errors support Indonesian and English.
