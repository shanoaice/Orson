module Orson.Alpm.FSharp

open Orson.Alpm

[<RequireQualifiedAccess>]
type InstallPackageAction =
  | Sync of name: string * repository: string option
  | LocalFile of path: string * sigLevel: SigLevel option
  | PackageView of package: PackageView

[<RequireQualifiedAccess; Struct>]
type RemovePackageAction = Remove of name: string

[<RequireQualifiedAccess>]
type SystemUpgradeAction =
  | None
  | Upgrade
  | AllowDowngrades

// INFO: Reject TransactionFlags.Recurse, TransactionFlags.Cascade, TransactionFlags.Unneeded, TransactionFlags.RecurseAll
//      when a transaction plan is mixing install and remove actions. These flags are only valid
//      in remove-only transactions and gets ignored in mixed transactions, which can lead to unexpected results.
// Additionally, ALPM_EVENT_OPTDEP_REMOVAL is also skipped in mixed transactions.
// This cannot be fixed, so just noting it here.
type TransactionPlan =
  {
    Install: InstallPackageAction list
    Remove: RemovePackageAction list
    SystemUpgrade: SystemUpgradeAction
    Flags: TransactionFlags
  }
