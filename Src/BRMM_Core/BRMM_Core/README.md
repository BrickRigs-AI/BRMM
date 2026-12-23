# BRMM Core

`BrmmCoreClient` contains the BRMM API calls and modpack installation logic without depending on the BRMM UI.

```csharp
using BRMM_Core;
using System.Text.Json;

using var brmm = new BrmmCoreClient();
BrmmUser user = await brmm.LoginAsync(token);
IReadOnlyList<ModCard> mods = await brmm.GetModsAsync();
JsonElement additionalInfo = await brmm.GetAdditionalInfoAsync();
Modpack downloaded = await brmm.DownloadModpackAsync(token, modpackId, applicationDirectory);

Modpack modpack = JsonSerializer.Deserialize<Modpack>(modpackJson)
	?? throw new InvalidDataException("Invalid modpack JSON.");
await brmm.LoadModpackAsync(
	modpack,
	mods,
	token,
	applicationDirectory,
	gameDirectory);
```

`applicationDirectory` is the mod manager's data directory (containing `Mods`, `Modpacks`, and `mods.config`); `gameDirectory` is the Brick Rigs install directory. Modpack and mod DTO property names match the `.brm` format used by BRMM. `ModCard` also exposes its owner, member authors, beta testers, links, and creation time for detail screens. Loading downloads missing or out-of-date mods, updates the modpack entries' `ModVersion`, disables installed `.pak` files, then installs/enables the requested mods. `BrmmCoreStorage` provides shared local modpack CRUD/import/export, Steam game-path detection, and game launching. Both BRMM_EXP and BRMM_TUI reference this library. All network methods support `CancellationToken`; the constructor also accepts an `HttpClient` and API base URI for custom hosting or testing.
