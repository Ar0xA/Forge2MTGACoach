# Forge2MTGACoach

[![Build and test](https://github.com/Ar0xA/Forge2MTGACoach/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/Ar0xA/Forge2MTGACoach/actions/workflows/build.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

Forge2MTGACoach lets you use MTGA Coach Open during a local Forge Web game. You play in Firefox and the desktop app writes an Arena-compatible `Player.log` for Coach. The bridge works with the stock Forge Web server.

**[Download 0.1 BETA](https://github.com/Ar0xA/Forge2MTGACoach/releases/tag/v0.1-beta)** · [Report a bug](https://github.com/Ar0xA/Forge2MTGACoach/issues)

## Downloads

| Platform | Package | Start the app |
| --- | --- | --- |
| Windows x64 | [Windows ZIP](https://github.com/Ar0xA/Forge2MTGACoach/releases/download/v0.1-beta/Forge2MTGACoach-0.1-beta-win-x64.zip) | Extract the whole ZIP and run `Forge2MTGACoach.exe`. |
| Linux x64 | [Linux tar.gz](https://github.com/Ar0xA/Forge2MTGACoach/releases/download/v0.1-beta/Forge2MTGACoach-0.1-beta-linux-x64.tar.gz) | Extract the archive and run `./Forge2MTGACoach` from the extracted folder. |

Both downloads include the .NET runtime. Install Firefox, Forge Web and MTGA Coach Open separately. Run Coach once to configure your model, then exit it before launching a Forge coaching session.

## Quick start

1. Start Forge Web on this computer. Paste its complete local game link into **Forge web address**. If the green check says **full link required**, include the access token from Forge.
2. Click **Open Forge**. The app opens Firefox with the bridge built in. Keep that window open and enter a game.
3. Leave the player name blank for automatic detection. Click **Check name** to verify your seat. Compare the displayed hand and life totals with Forge.
4. Choose the Coach executable and click **Launch Coach**. The first launch prepares the card database. Using this button gives Coach access to Forge cards that have no Arena ID.
5. Exit Coach when done. The bridge runs Coach in a private profile so it can keep your Arena settings intact. If cleanup fails, close Coach and use **Finish cleanup**.

The green checks track the Forge server and the Coach process. Look for **Live** and a rising update count to confirm that the game is reaching the bridge. If updates stop, check the address, close extra Forge tabs and reopen the game through **Open Forge**.

## What to expect in the beta

The bridge shares your hand, visible cards, life, mana and turn information with Coach. Opponents’ private hands and libraries are represented by counts. Card names and rules can come from the local card catalog, Forge definitions or the visible face of a new card.

Use one local player seat. The bridge has been tested with a two-player game and a four-player Commander position. Coach can still suggest illegal targets and may overlook opponents or Commander rules. Check each recommendation in Forge.

The generated `Player.log` can include your hand. Coach reads that file and uses the model provider you configured. Keep the output in a dedicated directory. When [reporting an issue](https://github.com/Ar0xA/Forge2MTGACoach/issues), include the operating system, Forge and Coach versions, game format, and steps to reproduce. Remove access tokens, settings, API keys and private game information.

## Build and test

Install the .NET 10 SDK and run these commands from the repository root.

```sh
dotnet build
dotnet run --project Tests/BridgeChecks.csproj
dotnet run --project Forge2MTGACoach.csproj
```

[GitHub Actions](https://github.com/Ar0xA/Forge2MTGACoach/actions) runs the bridge checks and produces self-contained Windows and Linux builds. The built-in browser script is an embedded resource.

Forge2MTGACoach is an independent community project distributed under the [MIT license](LICENSE). Forge, MTGA Coach Open and game data remain subject to their own licenses.
