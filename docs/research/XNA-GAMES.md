# Xbox 360 games built with XNA: what this pipeline can reach

Research date: 2026-12-13. Web research only; no game files were downloaded, and every link
below goes to an informational page, a store/wiki page, a developer post or a source-code
repository. Like the rest of this repository, this file contains no game data.

How to read the confidence labels used below:

* **Confirmed**: a source states that this game (or this build of it) was made with XNA.
* **Likely**: strong indirect evidence (for example, a Dream.Build.Play entry, a contest that
  required XNA), but no source says the shipped Xbox 360 build is XNA.
* **Uncertain**: conflicting or missing evidence. Do not plan work on these before measuring.
* **Inferred**: a conclusion drawn from dates or from our own measurements, not stated by a source.

## 1. Executive summary

* **XBLA (Arcade) titles built with XNA: 11 confirmed, 5 likely, 3 uncertain.** Confirmed:
  Schizoid, The Dishwasher: Dead Samurai, Yo-Ho Kablammo, The Dishwasher: Vampire Smile,
  The Adventures of Shuggy, Bastion, Fez, Dust: An Elysian Tail, Skulls of the Shogun,
  Serious Sam Double D XXL and Charlie Murder. XBLA XNA games were a small niche: Microsoft
  only released the "Xbox LIVE Arcade Extensions for XNA Game Studio" to licensed developers in
  March 2009 ([MCV](https://www.mcvuk.com/consoles/xbox-live-arcade-extensions-for-xna-game-studio-now-available)).
* **Only one of the 11 confirmed titles already has a PS3 version: Fez** (a full C++ port by
  BlitWorks, 2014). The other ten never came to PS3. Capsized (likely XNA) had a PS3 version
  cancelled, and a Monaco PS3 port was started but never finished.
* **Xbox Live Indie Games (XBLIG): 3,404 titles** were on the marketplace when it was delisted
  ([Delisted Games](https://delistedgames.com/?p=3932)). The store closed on **7 October 2017**
  (moved from 29 September), and owners can still re-download what they bought
  ([Wikipedia](https://en.wikipedia.org/wiki/Xbox_Live_Indie_Games), [Xona](https://xona.com/2017/10/14.html)).
  Every XBLIG title was an XNA Game Studio game. XBLIG games use XNA 3.0, 3.1 or 4.0. Their
  packages are not standalone: they install as DLC content for an XNA launcher
  ([Xenia Edge README](https://raw.githubusercontent.com/has207/xenia-edge/HEAD/README.md)).
* **Top next targets:** (1) The Dishwasher: Vampire Smile (same studio and same kind of game as
  Charlie Murder; 2D, Xbox Live features), (2) Dust: An Elysian Tail (2D; adds Video and
  Song/MediaPlayer), (3) Bastion, Shuggy, Skulls of the Shogun and Serious Sam Double D XXL
  (2D, no PS3 version). The Dishwasher: Dead Samurai has the most preservation value: its PC
  port was announced but never shipped. It predates XNA 4.0, though, so it needs an XNA 3.x
  layer first. Details are in section 6.
* **Nobody has published what this project does.** I found no public project that takes an
  Xbox 360 XNA package's CIL and runs it natively on a PS3. The closest prior art:
  BlitWorks' commercial C#-to-C++ tool ("Unsharper", used for Bastion on Vita) and its C++ Fez
  ports for PlayStation; Sickhead's BRUTE IL-to-C++ transpiler for modern console ports; Mono's
  static PowerPC compiler on the licensed PS3 SDK (2009) and Unity's Mono AOT on PS3; JSIL
  (CIL to JavaScript); and XnaToFna, which "goes as far as booting some X360 games on Android".
* **Surprises:**
  * Serious Sam Double D XXL is an XNA game that also shipped on a retail disc (Serious Sam
    Collection), altered to run without an Xbox Live connection.
  * CarneyVale: Showtime is often listed as an XBLA game. It actually shipped on Community Games
    (XBLIG).
  * Four confirmed or likely XBLA XNA titles came out before XNA 4.0 existed (16 Sep 2010).
    This project's content reader accepts only XNB format 5 (XNA 4.0)
    ([CONTENT.md](../CONTENT.md)), so those games need an XNA 3.x layer.
  * Schizoid's developers said in 2007 that most of the code was C#, "with C/C++ for tight
    loops". Check its package for native code before assuming it is pure CIL.

## 2. XBLA titles built with XNA

Our own measurement of Charlie Murder ([ANALYSIS.md](../ANALYSIS.md)) shows what an XBLA XNA
package looks like: a `LIVE` STFS package of content type `0x000D0000` (Arcade title), a
`default.xex` launcher that boots the .NET Compact Framework, the game assembly wrapped in
`game.exe.xex`, the runtime and XNA 4.0 for Xbox under `Runtime/v4.0/`, and `.xnb` and XACT
content. The game references `Microsoft.Xna.Framework.Xdk`, the XBLA-only extension assembly.
The XBLA extensions added the "Rich User Experience and Achievements necessary for
certification" ([MCV, 24 Mar 2009](https://www.mcvuk.com/consoles/xbox-live-arcade-extensions-for-xna-game-studio-now-available)),
so expect every XBLA XNA title to reference that assembly too (inferred).

### 2.1 Confirmed

| # | Title | Developer | XBLA release | Evidence | Later platforms (engine where known) | PS3 version? |
| ---: | --- | --- | --- | --- | --- | --- |
| 1 | Schizoid | Torpex Games | 9 Jul 2008 | Engine XNA; "first Xbox Live Arcade game built with XNA Game Studio Express" ([Wikipedia](https://en.wikipedia.org/wiki/Schizoid_(video_game))); "first game to be released commercially on the Xbox 360 that was built completely using XNA Game Studio" ([XNA team blog](https://learn.microsoft.com/en-us/archive/blogs/xna/congratulations-torpex-games)) | None found | No |
| 2 | The Dishwasher: Dead Samurai | Ska Studios (James Silva) | 1 Apr 2009 | Engine XNA; won Dream.Build.Play 2007 and an XBLA contract ([Wikipedia](https://en.wikipedia.org/wiki/The_Dishwasher:_Dead_Samurai)) | Windows port announced; Wikipedia still lists it as TBA | No |
| 3 | Yo-Ho Kablammo | Canalside Studios | 2 Sep 2009 | DBP 2007 runner-up with an XBLA contract; "see what can be achieved with XNA" ([Microsoft UK blog](https://learn.microsoft.com/en-nz/archive/blogs/edunhill/yoho-kablammo-sets-sail)); release date ([Wikipedia](https://en.wikipedia.org/wiki/Yo-Ho_Kablammo)) | None found | No |
| 4 | The Dishwasher: Vampire Smile | Ska Studios | 6 Apr 2011 | Engine XNA ([Wikipedia](https://en.wikipedia.org/wiki/The_Dishwasher:_Vampire_Smile)) | Windows, Linux, macOS (12 May 2017), FNA port by Ethan Lee with FNA.Steamworks ([GamingOnLinux](https://www.gamingonlinux.com/2016/11/the-dishwasher-vampire-smile-charlie-murder-coming-to-linux-porting-done-by-ethan-lee/page=1/), [PCGamingWiki FNA list](https://www.pcgamingwiki.com/wiki/Engine:FNA)) | No |
| 5 | The Adventures of Shuggy | Smudged Cat Games | 15 Jun 2011 | Engine XNA ([Wikipedia](https://en.wikipedia.org/wiki/The_Adventures_of_Shuggy)); "Shuggy" was a DBP 2007 entry ([Wikipedia: Dream Build Play](https://en.wikipedia.org/wiki/Dream_Build_Play)) | Windows; Linux and OS X (2015), FNA ([PCGamingWiki FNA list](https://www.pcgamingwiki.com/wiki/Engine:FNA)) | No |
| 6 | Bastion | Supergiant Games | 20 Jul 2011 | Engine Microsoft XNA ([Wikipedia](https://en.wikipedia.org/wiki/Bastion_(video_game))) | Windows/Mac/Linux (now FNA, [PCGamingWiki](https://www.pcgamingwiki.com/wiki/Bastion)); iPad via a MonoGame fork ([Game Developer](https://gamedeveloper.com/programming/from-xna-to-monogame)); PS Vita via BlitWorks' C#-to-C++ tool ([Game Developer postmortem](https://gamedeveloper.com/programming/postmortem-porting-bastion-to-psvita)); PS4 (2015), Xbox One, Switch | No |
| 7 | Fez | Polytron | 13 Apr 2012 | Written in "Visual C# Express and XNA Game Studio Express" on the custom "Trixel" engine ([Wikipedia](https://en.wikipedia.org/wiki/Fez_(video_game)), [Development of Fez](https://en.wikipedia.org/wiki/Development_of_Fez)) | Windows/Linux/Mac (FNA, [PCGamingWiki](https://www.pcgamingwiki.com/wiki/Fez)); PS3/PS4/Vita (2014) as a "full port into the C++ programming language" by BlitWorks ([Wikipedia](https://en.wikipedia.org/wiki/Development_of_Fez), [Game Developer](https://www.gamedeveloper.com/production/what-exactly-goes-into-porting-a-video-game-blitworks-explains)); iOS, Switch | **Yes** (C++ port, 2014) |
| 8 | Dust: An Elysian Tail | Humble Hearts (Dean Dodrill) | 15 Aug 2012 | Engine XNA; DBP 2009 winner ([Wikipedia](https://en.wikipedia.org/wiki/Dust:_An_Elysian_Tail)) | Windows (2013, XNA), Mac/Linux (FNA) ([PCGamingWiki](https://www.pcgamingwiki.com/wiki/Dust:_An_Elysian_Tail)); PS4 (2014), iOS (2015), Switch (2018) | No |
| 9 | Skulls of the Shogun | 17-BIT | 30 Jan 2013 | Engine "XNA MonoGame" ([Wikipedia](https://en.wikipedia.org/wiki/Skulls_of_the_Shogun)); "built in XNA and just released on XBLA" ([Game Developer, Feb 2013](https://gamedeveloper.com/business/reflections-on-xna)) | Windows 8 via MonoGame ([Game Developer](https://gamedeveloper.com/programming/from-xna-to-monogame)); Steam (FNA, [PCGamingWiki list](https://www.pcgamingwiki.com/wiki/Engine:FNA)); iOS, Android, Ouya, PS4 (2015), Switch (2019) | No |
| 10 | Serious Sam Double D XXL | Mommy's Best Games | 20 Feb 2013 | Engine XNA, reusing the engine of the XBLIG game Weapon of Choice ([Wikipedia](https://en.wikipedia.org/wiki/Serious_Sam_Double_D), [Game Developer](https://gamedeveloper.com/business/reflections-on-xna)) | Windows (Double D 2011; XXL update 2013). Also on disc in the Xbox 360 "Serious Sam Collection", altered to run without Xbox Live | No |
| 11 | Charlie Murder | Ska Studios | 14 Aug 2013 | "Created using Microsoft XNA tools" ([Wikipedia](https://en.wikipedia.org/wiki/Charlie_Murder)); XNA 4.0 assemblies measured in [ANALYSIS.md](../ANALYSIS.md) | Windows, Linux, macOS (12 May 2017), FNA ([GamingOnLinux](https://www.gamingonlinux.com/2016/11/the-dishwasher-vampire-smile-charlie-murder-coming-to-linux-porting-done-by-ethan-lee/page=1/)) | Only this project |

### 2.2 Likely (Dream.Build.Play origin; the 360 build is not confirmed)

Dream.Build.Play was an XNA contest. Its winners received XBLA invitations
([Game Developer, Oct 2008](https://www.gamedeveloper.com/game-platforms/microsoft-reveals-dream-build-play-competition-winners)).
Wikipedia's [Dream Build Play](https://en.wikipedia.org/wiki/Dream_Build_Play) page lists which
entries later reached XBLA.

| Title | Developer | XBLA release | Evidence | Caveat | PS3 version? |
| --- | --- | --- | --- | --- | --- |
| Blazing Birds | Vector 2 Games (now Silver Dollar Games) | 20 May 2009 | DBP 2007 co-winner with an XBLA deal ([GameSpot](https://www.gamespot.com/news/6176569.html/)); release ([Wikipedia](https://en.wikipedia.org/wiki/Blazing_Birds)) | Its own page names no engine | No |
| Zeit² | Brightside Games | 12 Jan 2011 (also Windows) | "Zeit 2" was a DBP 2008 top-20 entry ([Wikipedia: DBP](https://en.wikipedia.org/wiki/Dream_Build_Play), [Wikipedia](https://en.wikipedia.org/wiki/Zeit%C2%B2)) | No engine named | No |
| Kung Fu Strike: The Warrior's Rise | 7Sixty (Western version of Qooc Soft's HurricaneX2) | 28 Mar 2012 | HurricaneX/HurricaneX2 placed in DBP 2008 and 2009 ([Game Developer](https://www.gamedeveloper.com/game-platforms/microsoft-reveals-dream-build-play-competition-winners), [Engadget](https://www.engadget.com/2012-02-16-7sixty-releasing-western-version-of-hurricanex2-on-xbla-as-kung.html), [Co-Optimus](https://www.co-optimus.com/article/7895/kung-fu-strike-the-warrior-s-rise-will-bust-xbla-heads-on-march-28.html)) | No engine named for the XBLA build | No |
| Capsized | Alientrap; XBLA version by Koohaus Games (publisher indiePub) | 5 Jul 2013 | DBP 2010 top-20 entry; the PC version runs on FNA, which implies XNA ([PCGamingWiki FNA list](https://www.pcgamingwiki.com/wiki/Engine:FNA)); 360 developer ([Shacknews](https://www.shacknews.com/article/70490/capsized-hitting-xbla-in-december)) | The 360 version was made by a different studio, and its tech is not documented | **Cancelled** ([Wikipedia](https://en.wikipedia.org/wiki/Capsized_(video_game))) |
| A.R.E.S.: Extinction Agenda EX | Extend Studio | 2 Oct 2013 | Infobox engine XNA ([Wikipedia](https://en.wikipedia.org/wiki/A.R.E.S.:_Extinction_Agenda)); A.R.E.S. reached XBLA from DBP 2010 ([Wikipedia: DBP](https://en.wikipedia.org/wiki/Dream_Build_Play)) | The infobox covers the series; the EX build is not described | No |

### 2.3 Investigated: uncertain or not XNA

| Title | XBLA release | Finding | PS3 version? |
| --- | --- | --- | --- |
| The Bridge | 13 Nov 2013 | DBP 2010 category award. SteamDB lists the PC build as XNA ([SteamDB](https://steamdb.info/tech/Engine/XNA)), but the Wikipedia infobox says Unity ([Wikipedia](https://en.wikipedia.org/wiki/The_Bridge_(video_game))). **Uncertain** | Yes (2015) |
| Cloudberry Kingdom | 31 Jul 2013 | DBP 2009 top-20 entry. The developer described "rewriting the code from C# with the DirectX stack" into C++ for Wii U ([Nintendo Life](https://nintendolife.com/news/2012/11/developer_interview_pwnee_studios_talks_about_cloudberry_kingdom_and_wii_u)). The 360 build may be C++. **Uncertain** | Yes (2013) |
| Monaco: What's Yours Is Mine | 10 May 2013 | An early 2009 version was XNA ([Wikipedia](https://en.wikipedia.org/wiki/Monaco:_What%27s_Yours_Is_Mine)), but in 2011 the game was moved to Empty Clip's RapidFire engine ([Game Developer](https://gamedeveloper.com/programming/igf-grand-prize-xna-game-em-monaco-em-getting-ported-to-other-platforms)). **Probably not XNA** | Port started, never finished |
| Terraria (Xbox 360 Edition) | 2013 | The PC original is XNA, but the console version was a "complete re-write" by Engine Software ([XBLA Fans](https://xblafans.com/63861-63861.html)). **Not an XNA target** | Yes (separate port) |
| CarneyVale: Showtime | Dec 2008 | XNA, DBP 2008 winner, but shipped on **Community Games (XBLIG)**, not XBLA ([GAMBIT](https://gambit.mit.edu/updates/2008/12/carneyvale_showtime_available.php), [Wikipedia](https://en.wikipedia.org/wiki/CarneyVale:_Showtime)) | No |
| ilomilo, Full House Poker, Raskulls, Chime, The Splatters | 2010-2012 | Checked because they share the Windows Phone 7/indie era. No source names XNA for the 360 builds ([ilomilo](https://en.wikipedia.org/wiki/Ilomilo), [Full House Poker](https://en.wikipedia.org/wiki/Full_House_Poker), [Raskulls](https://en.wikipedia.org/wiki/Raskulls), [Chime](https://en.wikipedia.org/wiki/Chime_(video_game)), [The Splatters](https://en.wikipedia.org/wiki/The_Splatters)). **No evidence; do not assume** | Chime: yes (Chime Super Deluxe) |

The "XNA games on XBLA" that The Guardian reported in February 2008 (JellyCar, Proximity HD,
Culture and a Dishwasher demo, [via inkl](https://www.inkl.com/news/xna-and-the-future-of-bedroom-coding-part-one))
were free community demos played through the "XNA Creators Club Game Launcher"
([Xbox Wire](https://news.xbox.com/en-us/?p=180758)), not XBLA releases.

### 2.4 XNA version by release date (inferred)

XNA Game Studio versions: 2.0 on 13 Dec 2007, 3.0 on 30 Oct 2008, 4.0 on 16 Sep 2010
([Wikipedia](https://en.wikipedia.org/wiki/Microsoft_XNA)), and 3.1 in June 2009
([MCV](https://mcvuk.com/business-news/consoles/microsoft-renames-community-games-updates-xna/)).
A game cannot use a version released after it shipped, so:

| Released before | Titles | XNA version |
| --- | --- | --- |
| XNA 3.0 (Oct 2008) | Schizoid | 1.x/2.0 era |
| XNA 3.1 (Jun 2009) | The Dishwasher: Dead Samurai, Blazing Birds | 3.0 or older |
| XNA 4.0 (Sep 2010) | Yo-Ho Kablammo | 3.1 or older |
| After Sep 2010 | All others | 3.1 or 4.0; **measure each one**. Charlie Murder is 4.0 (measured) |

XNA 4.0 broke the API on purpose. Breaking changes include state objects instead of render
states, `EffectPass.Apply` instead of `Effect.Begin/End`, typed vertex buffers,
`RenderTarget2D` becoming a `Texture2D`, the removal of `VertexShader`/`PixelShader`, point
sprites and `StorageContainer.TitleLocation`, and Color byte order changing from BGRA to RGBA
([Shawn Hargreaves, 2010](https://www.shawnhargreaves.com/blog/breaking-changes-in-xna-game-studio-4-0.html)).
A pre-4.0 title therefore needs a separate 3.x API surface, not just extra members.

## 3. Xbox Live Indie Games (XBLIG)

### 3.1 Service facts

| Fact | Value | Source |
| --- | --- | --- |
| Beta / launch | Closed beta 21 May 2008; launched as "Xbox Live Community Games" with the New Xbox Experience on 19 Nov 2008 | [Wikipedia](https://en.wikipedia.org/wiki/Xbox_Live_Indie_Games) |
| Renamed | "Xbox Live Indie Games" with XNA 3.1 (June 2009) | [Wikipedia](https://en.wikipedia.org/wiki/Xbox_Live_Indie_Games), [MCV](https://mcvuk.com/business-news/consoles/microsoft-renames-community-games-updates-xna/) |
| Number of games | 3,404 titles on the marketplace on 9 Oct 2017; first was Cubage (3 Nov 2008), last was Solaroids: Prologue (25 Oct 2016). Wikipedia: "over 3,300" by Nov 2014 | [Delisted Games](https://delistedgames.com/?p=3932), [Wikipedia](https://en.wikipedia.org/wiki/Xbox_Live_Indie_Games) |
| Shutdown | Announced 9 Sep 2015 (new Creators Club memberships ended that day); marketplace delisted on 7 Oct 2017 (moved from 29 Sep); owners can keep playing and re-downloading | [Delisted Games](https://delistedgames.com/?p=3932), [Xona](https://xona.com/2017/10/14.html), [Wikipedia](https://en.wikipedia.org/wiki/Xbox_Live_Indie_Games) |
| XNA required | Yes. Games were built with XNA Game Studio in C# or VB.NET, submitted through the Creators Club/App Hub and peer-reviewed. MobyGames defines the category as "Xbox 360 games written in XNA Game Studio" | [Wikipedia](https://en.wikipedia.org/wiki/Xbox_Live_Indie_Games), [MobyGames](https://www.mobygames.com/attributes/attribute/1277/), [Giant Bomb](https://giantbomb.com/wiki/Concepts/Xbox_Live_Indie_Games) |
| XNA versions | 3.0/3.1 games, plus 4.0 from 8 Nov 2010. From Feb 2011, 3.1 games and updates were no longer accepted, but existing 3.0/3.1 games kept working. So the catalog is a **mix of 3.0, 3.1 and 4.0** | [App Hub blog, 8 Nov 2010](https://learn.microsoft.com/en-us/archive/blogs/xna/xblig-4-0-submission-now-open-on-app-hub), [App Hub blog, Feb 2011](https://learn.microsoft.com/it-it/archive/blogs/xna/peer-review-pipeline-closed-for-new-xna-gs-3-1-games-or-updates-on-app-hub) |
| Size and price limits | 150 MB, raised to 500 MB on 4 Jan 2012 (over 150 MB required at least 240 points). Prices 80/240/400 points (200/400/800 before Aug 2009). 70% revenue share | [Wikipedia](https://en.wikipedia.org/wiki/Xbox_Live_Indie_Games) |
| Kinect | Never available to XNA. "There's no Kinect support through XNA today" (Nov 2010); no later XNA release added it. The last release, 4.0 Refresh (Oct 2011), added only Windows Phone 7.5 and VB support | [Game Developer](https://gamedeveloper.com/game-platforms/microsoft-xna-will-support-kinect-eventually), [Game Informer](https://gameinformer.com/b/news/archive/2010/08/05/no-indie-games-on-kinect.aspx), [Wikipedia](https://en.wikipedia.org/wiki/Microsoft_XNA) |

### 3.2 How XBLIG packages are structured on the console

| Question | Answer | Source |
| --- | --- | --- |
| Standalone package? | **No.** "XBLIG titles require an XNA runtime and launcher. The titles are not proper game packages like everything else and instead install as DLC content for the launcher." The XNA runtime arrives as an update to the launcher | [Xenia Edge README](https://raw.githubusercontent.com/has207/xenia-edge/HEAD/README.md) |
| Content type | STFS content types include `0x02000000` "Community Game" and `0x000E0000` "XNA" (compare XBLA `0x000D0000`); the same values appear as content-type folders under a Title ID directory | [free60 STFS](https://free60.org/System-Software/Formats/STFS/), [ConsoleMods](https://consolemods.org/wiki/Xbox_360:Files_and_Directories) |
| Signing | Marketplace downloads are `LIVE` packages signed by Microsoft (RSA signature over the header hash). The console verifies them; only Microsoft holds the private key. Reading them is fine; rebuilding them is not possible | [free60 STFS](https://free60.org/System-Software/Formats/STFS/) |
| `.ccgame` | A **developer-side** "App Hub Game Package" made by `xnapack`. It holds the built executable and assets but no source, and was used for peer review and sharing. It was unpacked to a console through XNA Game Studio Connect. It is not the marketplace format. Microsoft calls it a "compressed format" and does not document encryption | [Sharing Your Game Package](https://learn.microsoft.com/en-us/previous-versions/windows/xna/bb464158(v=xnagamestudio.41)), [xnapack](https://learn.microsoft.com/cs-cz/previous-versions/windows/xna/ff434644(v=xnagamestudio.41)) |
| Assemblies inside? Encrypted? | **Not verified by any public source I found.** The Xenia Edge note (DLC for a launcher plus a separate runtime) suggests that the game assemblies and `.xnb` files sit in the DLC package and the CF/XNA runtime ships with the launcher, unlike XBLA, where the runtime is inside the game package. **Check on a legally owned package with `tools/stfs_extract.py`** before relying on this | Inferred from the README above and [ANALYSIS.md](../ANALYSIS.md) |
| Content format | XNB platform byte `x`. LZX/XMemCompress compression ([FEZ content spec](https://fezmodding.github.io/wiki/game/content_formats), [ShadowArtist201](https://shadowartist201.blogspot.com/2023/08/the-pain-of-xnb-container-fomat.html)). Big-endian S3TC textures ([VG Resource, 2022](https://archive.vg-resource.com/printthread.php?tid=40263)). Audio XNBs that contain XMA ([ShadowArtist201](https://shadowartist201.blogspot.com)). Xbox-compiled effects ("compiled as Shader 3.0 shaders regardless of the version specified", [Microsoft](https://learn.microsoft.com/en-us/previous-versions/windows/xna/bb203938(v=xnagamestudio.10))). XNA 3.x titles also use older XNB format versions, which `content/xnb.py` currently rejects ([CONTENT.md](../CONTENT.md)) | as listed |

### 3.3 Public lists and databases of XBLIG titles (information pages only)

| List | What it is |
| --- | --- |
| [MobyGames attribute "XNA Indie Games"](https://www.mobygames.com/attributes/attribute/1277/) | Largest structured catalog I found, about 1,360 entries with year and platform |
| [Delisted Games: Xbox Live Indie Games](https://delistedgames.com/?p=3932) | One entry for the whole service: counts, timeline, key titles |
| [Giant Bomb concept page](https://giantbomb.com/wiki/Concepts/Xbox_Live_Indie_Games) | Linked game list ("view all") and an incomplete list of games ported elsewhere |
| [Wikipedia: Xbox Live Indie Games](https://en.wikipedia.org/wiki/Xbox_Live_Indie_Games) | History, rules, notable titles |
| [Indie Gamer Chick](https://indiegamerchick.com/tag/xbox-live-indie-games-closing/) | Review site that covered hundreds of XBLIG titles |
| [Retronauts](https://retronauts.com/article/521/in-memoriam-xbox-live-indie-games), [Gaming Hell](https://gaminghell.co.uk/Xbox360Indies.html), [GamesRadar](https://www.gamesradar.com/best-xbox-indie-games-XBLIG) | Curated "best of" lists |

### 3.4 Notable XBLIG titles that became commercial hits elsewhere

| Title (developer) | XBLIG | Later | Source |
| --- | --- | --- | --- |
| CastleMiner Z (DigitalDNA Games) | 9 Nov 2011 | First XBLIG title to sell 1 million (Sep 2012), 1.5 million by Apr 2013. Online 2-8 player co-op. Steam remake announced Dec 2024 | [Wikipedia](https://en.wikipedia.org/wiki/CastleMiner_Z) |
| FortressCraft (ProjectorGames) | 8 Apr 2011 | Over US$1 million by Aug 2011. Rebuilt in Unity as FortressCraft Evolved | [Wikipedia](https://en.wikipedia.org/wiki/FortressCraft) |
| Breath of Death VII, Cthulhu Saves the World (Zeboyd Games) | 2010 | Steam sales (about $100,000) beat 18 months of Xbox sales within six days | [Wikipedia](https://en.wikipedia.org/wiki/Xbox_Live_Indie_Games) |
| One Finger Death Punch (Silver Dollar Games) | 24 Jun 2013 (Xbox 360, engine XNA) | Windows 2014, Android/iOS 2015, PS4 2020 | [Wikipedia](https://en.wikipedia.org/wiki/One_Finger_Death_Punch) |
| Escape Goat (MagicalTimeBean) | 2 Nov 2011 (Xbox 360, engine XNA) | Windows 2012, Linux/OS X 2013, Switch 2022; Escape Goat 2 on PS4 | [Wikipedia](https://en.wikipedia.org/wiki/Escape_Goat) |
| I MAED A GAM3 W1TH Z0MB1ES 1N IT!!!1 (Ska Studios) | 2009 | Steam (XNA) | [Game Developer](https://gamedeveloper.com/business/looking-back-at-xblig-the-do-it-yourself-console-marketplace), [SteamDB XNA list](https://steamdb.info/tech/Engine/XNA) |
| Hidden in Plain Sight, Mount Your Friends, DLC Quest | 2011-2013 | All on Steam as XNA games; all on GamesRadar's best-XBLIG list | [SteamDB](https://steamdb.info/tech/Engine/XNA), [GamesRadar](https://www.gamesradar.com/best-xbox-indie-games-XBLIG) |
| Soulcaster (MagicalTimeBean) | XBLIG | PC via FNA | [Game Developer](https://gamedeveloper.com/business/reflections-on-xna), [PCGamingWiki FNA list](https://www.pcgamingwiki.com/wiki/Engine:FNA) |
| Protect Me Knight | XBLIG | Sequel on 3DS as Gotta Protectors | [Retronauts](https://retronauts.com/article/521/in-memoriam-xbox-live-indie-games) |
| Weapon of Choice, Shoot 1UP (Mommy's Best Games) | XBLIG | Led to the official Serious Sam Double D (XBLA, section 2) | [Game Developer](https://gamedeveloper.com/business/looking-back-at-xblig-the-do-it-yourself-console-marketplace) |

## 4. Existing tools and GitHub projects

### 4.1 Packages and executables (STFS, XEX)

| Tool | One-line description |
| --- | --- |
| [Velocity](https://github.com/Hetelek/Velocity) | Qt desktop browser/editor for STFS, FATX, XDBF, SVOD and GDFX, built on XboxInternals |
| [emoose/xbox-reversing](https://github.com/emoose/xbox-reversing) | `stfschk` (verifies STFS hashes and signatures), an IDA loader and 010 Editor templates for STFS/GDFX/XDBF/XEX |
| [emoose/idaxex](https://github.com/emoose/idaxex) | IDA loader plus `xex1tool` for XEX1/XEX2, compressed or encrypted (retail, devkit and pre-release keys) |
| [rene0/xbox360](https://www.github.com/rene0/xbox360) | `extract360.py` and an XTAF filesystem parser (archived Feb 2024) |
| [free60 STFS spec](https://free60.org/System-Software/Formats/STFS/) | Format reference, including the content-type table (`0x000D0000` Arcade, `0x000E0000` XNA, `0x02000000` Community Game) |
| This repo: `tools/stfs_extract.py` | Our extractor, with every block hash-verified ([ANALYSIS.md](../ANALYSIS.md)) |

### 4.2 XNB and content

| Tool | One-line description |
| --- | --- |
| [XNB format documentation (Shawn Hargreaves, 2011)](https://www.shawnhargreaves.com/blog/xnb-file-format-documentation.html) | Official XNA 4.0 XNB specification with a C++ sample parser |
| [FEZ content specification](https://fezmodding.github.io/wiki/game/content_formats) | XNB header fields, platform byte `w`/`m`/`x`, LZX flag, FEZ `.pak` layout |
| [FEZRepacker](https://github.com/FEZModding/FEZRepacker) | Unpacks and repacks FEZ `.pak` archives (PC version) |
| [XnaConvert](https://github.com/Athari/XnaConvert) | Converts XNB Texture2D to PNG for XNA 1.0-4.0. Does not mention 360 XNBs |
| [xnbcli](https://github.com/LeonBlade/xnbcli) | Packs and unpacks XNB with LZX, built for Stardew Valley, with basic XACT groundwork. No 360 support mentioned |
| [pyxnb](https://github.com/roysmeding/pyxnb), [xnbread](https://github.com/dolkow/xnbread) | Python XNB readers (pyxnb has no compression support; xnbread was tested on Stardew Valley) |
| [ShadowArtist201's blog](https://shadowartist201.blogspot.com) | An XBLIG archivist's notes: decoding audio XNBs including XMA (2023), rebuilding XACT for FNA/MonoGame (2024), converting Effect XNBs to HLSL (2026) |
| This repo: `content/` | Our 360 converter: LZX, Xenos untiling and endian swaps, DXT, SpriteFont, Xenos shader microcode, XACT ([CONTENT.md](../CONTENT.md)). As far as I found, the most complete public 360 XNB pipeline |

### 4.3 Running XNA games, including 360 builds, on other systems

| Project | One-line description |
| --- | --- |
| [FNA](https://github.com/FNA-XNA/FNA) | Accurate XNA 4.0 reimplementation. Its `ContentManager` accepts the `x` (Xbox 360) platform byte ([source](https://raw.githubusercontent.com/FNA-XNA/FNA/master/src/Content/ContentManager.cs)), but it does not support XMA/xWMA, WMA or WMV ([FNA docs 2a](https://fna-xna.github.io/docs/2a:-Building-XNA-Games-with-FNA)) |
| [XnaToFna](https://github.com/0x0ade/XnaToFna) | MonoMod relinker from XNA 4.0 to FNA (Net/GamerServices go to FNA.NetStub). "Goes as far as booting some X360 games on Android". Credits Iced Lizard Games for donated X360 titles |
| [XnaToFna-Tracker](https://github.com/0x0ade/XnaToFna-Tracker) | Per-game compatibility reports for XnaToFna |
| MonoGame | XNA-API reimplementation, used for Skulls of the Shogun (Windows 8) and Bastion (iPad) ([Game Developer](https://gamedeveloper.com/programming/from-xna-to-monogame)) |
| FNA.Steamworks | Ethan Lee's reimplementation of XNA4 Xbox Live features, used for the Vampire Smile and Charlie Murder PC ports ([GamingOnLinux](https://www.gamingonlinux.com/2016/11/the-dishwasher-vampire-smile-charlie-murder-coming-to-linux-porting-done-by-ethan-lee/page=1/)) |
| [Xenia](https://github.com/xenia-project/xenia), [Xenia Canary](https://github.com/xenia-canary/xenia-canary), [Xenia Edge](https://raw.githubusercontent.com/has207/xenia-edge/HEAD/README.md) | 360 emulators. Running an XNA game means emulating the CF JIT. Xenia Edge documents the XBLIG setup (system files, launcher, runtime update). Per-title status is in [game-compatibility](https://www.github.com/xenia-project/game-compatibility). I found no consolidated write-up of XNA-specific Xenia issues |
| [XenonRecomp](https://github.com/bitedits/XenonRecomp), [ReXGlue SDK](https://github.com/rexglue/rexglue-sdk) | Static recompilers from 360 PowerPC to C++, for native games. Not useful for XNA titles: they would recompile Microsoft's CLR, not the game ([ANALYSIS.md](../ANALYSIS.md)) |

### 4.4 Decompilers

| Tool | One-line description |
| --- | --- |
| [ILSpy](https://github.com/icsharpcode/ILSpy) | Open-source .NET decompiler; the FEZ modding wiki recommends it with "C# 5.0 / VS 2012" output and warns against redistributing the result ([guide](https://fezmodding.github.io/wiki/guides/game_decompilation)) |
| [dnSpyEx](https://github.com/dnSpyEx/dnSpy) | Community fork of dnSpy: .NET debugger and assembly editor |
| This repo: `tools/cilsurface` | Measures a game assembly's BCL/XNA surface ([API-SURFACE.md](../API-SURFACE.md)). The fastest way to size a new target |

### 4.5 Prior art: C# and XNA games on consoles and on PS3

| Work | What it shows |
| --- | --- |
| BlitWorks "Unsharper" ([Bastion Vita postmortem, 2015](https://gamedeveloper.com/programming/postmortem-porting-bastion-to-psvita)) | Commercial C#-to-C++ converter with a small custom .NET subset. Mono on Vita had GC deadlocks and ran at about 30 fps, so they converted to C++ instead |
| BlitWorks Fez PS3/PS4/Vita ([Game Developer, 2014](https://www.gamedeveloper.com/production/what-exactly-goes-into-porting-a-video-game-blitworks-explains)) | "There was no C# support for PlayStation platforms when we started the port", so they converted Fez and MonoGame to C++ |
| BRUTE ([article](https://quillfish-turtle-3xy3.squarespace.com/blog/csharp-on-game-consoles)) | IL-to-C++ transpiler by Tom Spillman, used by FNA and MonoGame console ports (Stardew Valley, TowerFall, Axiom Verge) |
| FNA on consoles ([Appendix B](https://fna-xna.github.io/docs/appendix/Appendix-B:-FNA-on-Consoles)) | Today all FNA console builds use NativeAOT, and shaders are precompiled from FNA3D traces |
| Mono on PS3 ([mono-project](https://www.mono-project.com/docs/about-mono/supported-platforms/playstation3), [de Icaza, Jun 2009](https://tirania.org/blog/archive/2009/Jun-08.html)) | A static PowerPC compiler ran "Hello World" on the PS3 native OS. Licensed through Novell, for registered PS3 developers only |
| Unity on PS3 ([Unity 5.3 manual](https://docs.unity3d.com/ru/530/Manual/ScriptingRestrictions.html)) | PS3 and Xbox 360 are listed as AOT-only Mono platforms: no `Reflection.Emit`, and generic virtual methods need care. The same constraints apply to cil2c |
| [JSIL](https://github.com/sq/JSIL) | CIL-to-JavaScript compiler (archived 2022). Its author ported Escape Goat to HTML5 ([Engadget, 2012](https://www.engadget.com/2012/09/08/escape-goat-makes-a-break-for-your-browser-this-weekend/)) |
| [IL2C](https://github.com/kekyo/IL2C), [IL2X](https://www.Github.com/reignstudios/IL2X) | Open-source CIL-to-C translators (IL2C needs only C99 and is experimental; IL2X targets C89+ and lists PPC among its goals) |
| [VitaMonoLoader](https://gamebrew.org/wiki/VitaMonoLoader) | Homebrew: Mono AOT to ARM on the Vita |
| PS3 homebrew | [PSL1GHT](https://github.com/ps3dev/PSL1GHT) is the open C/C++ SDK. In forums I found only questions about XNA or Mono on PS3 ([monoxna, 2008](https://groups.google.com/g/monoxna/c/gJ_AbCf_Mf4), [GameDev.net, 2013](https://gamedev.net/forums/topic/639447-ps3-games-in-c/)), no working project |

**Has anyone already done this?** I found no public project that runs an Xbox 360 XNA game
natively on a PS3, homebrew or otherwise. The only XNA-origin games on PS3 are official ports
rewritten in C++ (Fez, Terraria, Cloudberry Kingdom, Rogue Legacy and others). The idea
closest to this project, ahead-of-time compiling the game's CIL to native code with a
replacement BCL/XNA, is what BRUTE and Unsharper did for licensed developers who had source
code. Searches: "XNA PS3 homebrew", "Mono PS3 PSL1GHT", "CIL to C PS3", "Xbox 360 XNA game on
PS3", the celldotnet and monoxna groups, and the PS3/C# threads on GameDev.net.

## 5. XNA API features by game type

### 5.1 What Charlie Murder uses (measured)

From [API-SURFACE.md](../API-SURFACE.md): the game references XNA 4.0 `Framework`, `Game`,
`Graphics`, `Xact`, `Storage`, `GamerServices`, `Net` and `Xdk`.

* **Graphics:** `SpriteBatch`, `Texture2D`, `RenderTarget2D`, custom `Effect`, state objects,
  `SpriteFont` and `Viewport`. On `GraphicsDevice` it calls only `Clear`, `SetRenderTarget`,
  `Textures` and `Viewport`.
* **Content:** loads only `Texture2D`, `SpriteFont` and `Effect`; everything else is the
  game's own binary files.
* **Audio:** XACT only: `AudioEngine`, `WaveBank`, `SoundBank`, `Cue`, `AudioCategory`.
* **Not used:** `SoundEffect`, `Media` (Song/MediaPlayer), `Video`, keyboard/mouse,
  vertex/index buffers, draw-primitive calls, `BasicEffect`, `Model`, Avatar rendering.
* **Avatars:** only `AwardAvatarAssets` through `Xdk`.

### 5.2 Feature to titles map

"CM" means Charlie Murder.

| Feature | CM | Titles known to need it (source) | Notes |
| --- | --- | --- | --- |
| SpriteBatch 2D, RenderTarget2D, custom Effect | yes | Nearly all 2D titles: Dishwasher x2, Dust, Bastion, Shuggy, Skulls, Serious Sam DD | Main path already exists |
| Draw calls with VertexBuffer/IndexBuffer/VertexDeclaration (`DrawPrimitives`, `DrawUserPrimitives`, `DrawIndexedPrimitives`) | **no** | Fez: 3D "Trixel" engine that "tracks player-character Gomez in 3D space" ([Wikipedia](https://en.wikipedia.org/wiki/Development_of_Fez)); 3D XBLIG games such as CastleMiner Z ([Wikipedia](https://en.wikipedia.org/wiki/CastleMiner_Z)) | Biggest gap for any 3D game. Also note that the 360 "does not support dynamic vertex buffers using the Overwrite/Discard semantic" ([Microsoft](https://learn.microsoft.com/en-us/previous-versions/windows/xna/bb203938(v=xnagamestudio.10))) |
| BasicEffect / SkinnedEffect / Model | **no** | Expected in 3D XBLIG titles. No per-title source found | Needs built-in effect shaders on RSX |
| Custom 3D effects | partly (2D effects translated from Xenos microcode) | Fez: shader (FXC) files in its paks ([FEZ spec](https://fezmodding.github.io/wiki/game/content_formats), PC version) | The Xenos microcode path in `content/` applies; 3D adds vertex shaders that do real work |
| XACT | yes | Schizoid-era and later XBLA titles commonly used it, but no per-title source found | 360 wave banks use XMA ([Microsoft](https://learn.microsoft.com/en-us/previous-versions/windows/xna/bb203938(v=xnagamestudio.10)): XACT files are platform-specific) |
| SoundEffect / SoundEffectInstance | **no** | Fez (SoundEffect among its XNB types, [FEZ spec](https://fezmodding.github.io/wiki/game/content_formats)); XBLIG audio XNBs carrying XMA ([ShadowArtist201](https://shadowartist201.blogspot.com)) | Needs a SoundEffect reader and XMA decoding outside XACT |
| Song / MediaPlayer | **no** | Dust: the Windows build lists "Windows Media Player" as its audio middleware ([PCGamingWiki](https://www.pcgamingwiki.com/wiki/Dust:_An_Elysian_Tail)) | 360 Songs are WMA (FNA does not support WMA, [docs](https://fna-xna.github.io/docs/2a:-Building-XNA-Games-with-FNA)) |
| Video / VideoPlayer (XNA 3.1+) | **no** | Dust: FNA builds use Theora cutscenes ([PCGamingWiki](https://www.pcgamingwiki.com/wiki/Dust:_An_Elysian_Tail)), which implies `VideoPlayer` on 360 (inferred); XNA 3.1 added video for XBLIG ([MCV](https://mcvuk.com/business-news/consoles/microsoft-renames-community-games-updates-xna/)) | WMV on 360; needs a decoder or offline transcoding |
| Net (NetworkSession) and GamerServices | yes | Schizoid (Xbox Live co-op, [Wikipedia](https://en.wikipedia.org/wiki/Schizoid_(video_game))); Shuggy (online co-op and versus, [Wikipedia](https://en.wikipedia.org/wiki/The_Adventures_of_Shuggy)); Vampire Smile (Xbox Live features reimplemented by FNA.Steamworks, [GamingOnLinux](https://www.gamingonlinux.com/2016/11/the-dishwasher-vampire-smile-charlie-murder-coming-to-linux-porting-done-by-ethan-lee/page=1/)); CastleMiner Z (online 2-8 player co-op, [Wikipedia](https://en.wikipedia.org/wiki/CastleMiner_Z)) | The local/offline stub for CM carries over |
| `Xdk` extensions (achievements, presence, leaderboards, marketplace) | yes | Expected in every XBLA XNA title, since certification required achievements ([MCV](https://www.mcvuk.com/consoles/xbox-live-arcade-extensions-for-xna-game-studio-now-available)); absent from XBLIG (inferred) | Reuse as is |
| Avatars (`AvatarRenderer`, XNA 3.1+, Xbox only) | **no** (awards only) | XBLIG titles built around avatars, such as Avatar Paintball ([Game Developer](https://gamedeveloper.com/business/looking-back-at-xblig-the-do-it-yourself-console-marketplace)); API added in 3.1 ([MCV](https://mcvuk.com/business-news/consoles/microsoft-renames-community-games-updates-xna/)) | Avatar meshes and animations came from the console's system software, not the game package. Practically out of reach |
| Kinect | n/a | None. XNA never exposed Kinect ([Game Developer](https://gamedeveloper.com/game-platforms/microsoft-xna-will-support-kinect-eventually)) | No work needed |
| Threading (`Thread`, `SetProcessorAffinity`) | yes | Schizoid: heavy multicore threading ([Game Developer, 2007](https://www.gamedeveloper.com/game-platforms/gamefest-torpex-i-schizoid-i-get-technical-on-xna-game-studio)) | Already supported |
| XNA 3.x API and older XNB versions | **no** | Schizoid, Dishwasher: Dead Samurai, Blazing Birds, Yo-Ho Kablammo (section 2.4); many XBLIG games | A second API surface (render states, `Effect.Begin/End`, `GraphicsDevice.Vertices` and so on) |

## 6. What this means for the pipeline

Ranking criteria: (a) how close the game is to what Charlie Murder already exercises (XNA 4.0,
2D SpriteBatch, custom effects, XACT, Net/GamerServices/Xdk); (b) value (no PS3 version yet,
or no version anywhere else); (c) how much evidence there is. Start each one by running
`tools/cilsurface` on the user's own extracted assembly. That gives the exact XNA version and
the member gap against [API-SURFACE.md](../API-SURFACE.md) before any code is written.

| Rank | Target | Why | Expected new work | Risk |
| ---: | --- | --- | --- | --- |
| 1 | **The Dishwasher: Vampire Smile** | Same studio and genre as CM; 2D; Xbox Live features like CM (both needed FNA.Steamworks); no PS3 version | Probably small: the game's own data formats, maybe some extra members | XNA 3.1 vs 4.0 unknown (released Apr 2011) |
| 2 | **Dust: An Elysian Tail** | Best-known 2D XNA XBLA game; no PS3 version | `Video`/`VideoPlayer` (WMV) and `Song`/`MediaPlayer` (WMA); probably heavier effects and particles | Decoding WMV/WMA on the PPU/SPU, or transcoding offline |
| 3 | **Bastion** | Major 2D title; no PS3 version | Unknown audio path: the PC build uses FMOD ([PCGamingWiki](https://www.pcgamingwiki.com/wiki/Bastion)); check whether the 360 build uses XACT or native code | Native components would break the CIL-only assumption |
| 4 | **The Adventures of Shuggy** | 2D; Net (online co-op and versus) | Small to moderate | Low |
| 5 | **Skulls of the Shogun** | 2D; code already kept MonoGame-compatible | Small to moderate | Low |
| 6 | **Serious Sam Double D XXL** | 2D XNA engine; disc build exists | Small to moderate | Low |
| 7 | **The Dishwasher: Dead Samurai** | Only on Xbox 360 (PC port never shipped). Ska engine lineage | **XNA 3.0-era layer** plus older XNB versions | Medium; the same layer unlocks Schizoid, Blazing Birds, Yo-Ho Kablammo and many XBLIG titles |
| 8 | Schizoid, Blazing Birds, Yo-Ho Kablammo | Small XBLA games, no other versions | XNA 1.x-3.0 layer; Schizoid may contain native code | Medium to high |
| 9 | Zeit², Kung Fu Strike, Capsized, A.R.E.S. EX | Likely XNA; none on PS3 (Capsized's PS3 version was cancelled) | Confirm the engine first by inspecting the package | Engine unconfirmed |
| 10 | Fez | Confirmed XNA, but a native PS3 version already exists, and it is the only true 3D title on the list | Vertex/index buffers, draw calls, 3D effects | High effort, low novelty |

XBLIG as a second track:

* **Smoke test:** I MAED A GAM3 W1TH Z0MB1ES 1N IT!!!1 is a tiny Ska Studios XBLIG game. It
  exercises the XBLIG package layout (DLC for the launcher, runtime outside the package)
  with minimal API.
* **Then 2D titles with known audiences:** Escape Goat, One Finger Death Punch, Cthulhu Saves
  the World / Breath of Death VII, DLC Quest, Soulcaster.
* **Avoid at first:** avatar games (need system avatar assets), 3D voxel and online games such
  as CastleMiner Z and FortressCraft, and 3.0/3.1 titles until the 3.x layer exists.

Engineering items this research points to, in order of reach:

1. A `cilsurface` run per candidate (XNA version, referenced assemblies, member gap), checked
   into the docs without any game data.
2. XNB readers for other format versions (XNA 3.x), and `SoundEffect`/`Song`/`Video` readers.
3. Software XMA decoding for SoundEffect XNBs (XBLIG), plus WMA/WMV for Song and Video
   (Dust), or a transcoding step in `tools/convert_content.py`.
4. An XNA 3.x API surface (render states, `Effect.Begin/End`, old vertex APIs) for 2008-2010
   titles and older XBLIG games.
5. A 3D path (vertex/index buffers, `DrawPrimitives`, BasicEffect) only if Fez or XBLIG 3D
   games become a goal.

## 7. Open questions to verify by measurement (owned copies only)

* Are XBLIG game assemblies stored as plain PE/CLI files inside the DLC package, or wrapped
  or encrypted like CM's `game.exe.xex`? No public source answers this.
* The XNA version of each post-2010 XBLA title (section 2.4).
* Whether Schizoid and Bastion include native (PowerPC) code beside their CIL.
* The engine of the "likely" and "uncertain" titles in sections 2.2 and 2.3.
