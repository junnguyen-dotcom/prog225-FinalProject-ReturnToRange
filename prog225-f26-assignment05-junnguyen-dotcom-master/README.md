# PROG225 User Assignment

**Current stage: USER-LAB02, Basic User Functionality.**

The User Assignment is a series of labs that build one project, from a JSON user store to an
OAuth-protected API:

| Stage | Lab | Topic |
|---|---|---|
| USER-LAB01 | Lab 1 | Rebuilding the foundation |
| **USER-LAB02** | **Lab 2** | **Basic user functionality** (you are here) |
| USER-LAB03 | Lab 3 | Building an OAuth 2.0 token server |
| USER-LAB04 | Lab 4 | Putting the API behind OAuth |

This repo is where **USER-LAB02 (Lab 2)** starts. It is the finished **Lab 1** project, the one we
built together in class. You can spend the lab on the new work instead of rebuilding the old.

It has three projects that share one class library:

| Project | What it is |
|---|---|
| `UserProject` | Class library: `IUser`, `User`, `EncHelper` (password hashing), `UserManagement` (one JSON file per user) |
| `ClassesPractice` | Console app: register and log in from the terminal |
| `ClassesGUI` | .NET MAUI Blazor Hybrid app: register users and edit all users |

## Before you start

- **Visual Studio 2026** (or VS 2022 17.14+) with the *.NET Multi-platform App UI development* and
  *ASP.NET and web development* workloads.
- **.NET 10 SDK.** `dotnet --version` should print `10.x`.

## Check that it runs (5 minutes)

1. Open **`ClassesPractice.slnx`** in Visual Studio.
2. **Console:** right-click `ClassesPractice` and choose *Set as Startup Project*, then run it.
   Register a user, run it again and log in.
3. **GUI:** set `ClassesGUI` as the startup project. The target next to the green run button should say
   **Windows Machine**; if it says Android, pick Windows Machine from its drop-down. Run it, register a
   user, then restart the app and check that the user appears in the list.

If both work, open the Lab 2 handout and start at **Part A, Step 1**.

## Expected warnings (not errors)

The build shows a few yellow warnings. That is on purpose: they are the problems Lab 2 fixes.

- `SYSLIB0021: 'SHA256Managed' is obsolete`, in `EncHelper.cs`. Lab 2 replaces the hashing.
- `CS8600` / `CS8602` / `CS8603` possible-null warnings, in `UserManagement.cs`. Lab 2 rewrites these
  methods.

**Errors** (red) are not expected. If you get one, ask before you start Lab 2.

## Where your test users go

Each app saves users as `Users/<username>.json` **next to its own `.exe`**, so the console app and
the GUI each have their own `Users` folder. These folders are git-ignored on purpose, so your test
accounts never get committed.
