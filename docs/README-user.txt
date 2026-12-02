SMP Hair Auto 1.2.0
===================

Adds SMP physics (FSMP / hdtSMP64) to every non-SMP hair you have installed, on your own PC. It reads your mods (never
changes them) and writes one output mod: converted hair meshes, their physics XMLs, a head-and-neck collider, the body
collider set for BodySlide and a small ESL plugin (SMP Hair Auto.esp) that attaches the colliders to the hair. Named NPCs
(Mjoll, Sapphire, ...) who wear a converted hair get the physics and colliders too, with no Creation Kit (see "NPC faces").

SMPHairAuto.exe is the window. It drives smp-hair-tool.exe, which does the scanning, converting and inspecting.
Keep everything in this folder together. Nothing else needs installing: the .NET runtime is included.

Requirements
------------
- Skyrim Special Edition / Anniversary Edition with SKSE64.
- Faster HDT-SMP (FSMP) or HDT-SMP (hdtSMP64): it does the physics in game.
- BodySlide and Outfit Studio: to build the body colliders for your body (and to fine-tune weights by hand if wanted).
- RaceMenu (recommended): to re-pick a hair on an existing character.
- Mod Organizer 2 (tested). Vortex is supported in principle but NOT tested yet (see Vortex below).

Mod Organizer 2
---------------
1. MO2 > Settings > Workarounds > Executables Blacklist: add  smp-hair-tool.exe  on a line of its own, OK.
   REQUIRED: without it SMP Hair Auto will not scan, convert or inspect, and tells you so. (Inside MO2's virtual file system
   long conversions can crash and files can land in the wrong mod; the converter reads your mods folder directly and does
   not need it.)
2. MO2 > Tools > Executables (the gears icon) > "+" > Add from file... > pick SMPHairAuto.exe in this folder.
   Title: SMP Hair Auto. Leave the arguments empty, leave "Start in" EMPTY, and leave "Create files in mod instead of
   overwrite" UNTICKED. Apply / OK.
3. Pick "SMP Hair Auto" in MO2's executable drop-down and press Run. The window finds your MO2 mods folder, profiles
   folder and profile by itself (also when the mods folder was moved to another drive) and shows one line:
   "Using MO2: <mods>, profile <name> -> output <mods>\SMP Hair Auto". Press "Change..." only to use another mods folder
   or profile. Under MO2 the output mod is always <mods>\SMP Hair Auto. You do not need to create it first (an empty mod
   you made in MO2 for it is fine too). If a different mod already uses that name, the window asks, then renames that
   mod to "SMP Hair Auto (old <date>)" and creates a fresh one: nothing is ever deleted or overwritten.
4. Press "Scan hairs". It reads every hair in the profile's enabled mods, plus vanilla hair in the game's BSA archives.
   - Include (left) holds every hair to convert.
   - Exclude (right) holds hair already SMP from its own mod (locked), hair this tool already converted (move it back to
     re-convert), and hair-like objects that aren't head parts (armor hair).
   - Move hair between the lists with the buttons, a double-click or the right-click menu. Your moves are remembered;
     "Reset to defaults" forgets them.
5. Press "Convert included". Cancel stops after the current hair and keeps what is done.
   - "Use all CPU cores (parallel)": one hair per CPU thread at once (about 2x faster on an 8-core / 16-thread CPU).
     WARNING: the PC can become sluggish or unusable until the conversion finishes. The output is the same either way.
   - "Convert short hairs" (off by default): short hair (under 30 units, rigged strand by strand) is skipped, except
     hairs you moved to Include by hand. Short hairs are a known weak spot: their results may need the weights
     fine-tuned in Outfit Studio.
   - A conversion that crashes or is killed loses nothing that was finished: every hair is written whole or not at all,
     and the plugin is saved every 25 hairs. Scan and Convert again to do the rest.
6. Back in MO2, refresh (F5). Enable the "SMP Hair Auto" mod (below the hair mods it converted) and tick
   SMP Hair Auto.esp in the Plugins tab.
7. BodySlide: build the group "SMP Hair Auto - Collisions" for your body preset, into your BodySlide output mod.
8. In game, re-pick the hair in RaceMenu (or use a new character): saved characters keep the extra parts their hair had.
9. Optional: press "Inspect converted hairs" (see below).

Inspect converted hairs
-----------------------
Reads (never changes) every converted hair in the output mod and lists, worst first, what could make a hair fly off, tear
or sag in game: Problem (likely), Warning (may look wrong), Info. A hairline that is a copy of its hair is listed with it.
If a hair looks wrong in game, open its NIF from the output mod in Outfit Studio, select the flagged bones, and repaint
the weights (head or spine for hair that should stay still). Save, then press Inspect again.

1 inside head   A rope's first bone with 10%+ of its moving hair inside the head-and-neck collider (Problem: pushed out
                every frame, it can fly up); 5%+ of all moving hair inside it (Warning; Info for short hair).
2 bones/weights Physics bones not linked to the head or body, skinned bones missing from the XML, weights not adding up
                to 1 (Problem).
3 below neck    A rope hanging from the head but starting below the neck joint (Problem: it swings through the neck and
                shoulders when the head turns); 100+ vertices below the neck joint held by the head that move 2+ units on
                a 30-degree head turn (Warning).
4 far piece     A piece of hair on the other side of the head (front/back) from the chain it moves with (Problem);
                a piece 12+ units from its chain on its own side (Info: a wide sheet on one chain).
5 sag           Short-hair chains without a spring whose tips can sag 3+ units under gravity (Warning).
6 XML           No physics shape named after the head part (Problem: SMP will not move it); swing limits over 0.5 rad.
7 NIF           Vertices with more than 4 bone influences, or invalid or huge positions (Problem).

NPC faces (Creation Kit not needed)
-----------------------------------
Skyrim bakes the hair of every named NPC into a face file (FaceGen). A hair mod's new hair mesh therefore never shows on
Mjoll, Sapphire or any other named NPC who wears it: the game uses the baked copy, which has no physics. Normally you
would fix that in the Creation Kit (Ctrl+F4 per NPC). SMP Hair Auto does it for you:

- On Convert, after the hairs, it finds every NPC who wears a hair it converted, finds that NPC's baked face file (in your
  mods by priority, then in BSA archives, then the game's own files), adds the hair's physics to it, and writes the result
  into the output mod. The face is copied byte for byte and only the hair is changed; the result is checked file by file
  before it is written, and a face that fails the check is left alone and reported.
- NPC hair collides with the NPC: each patched face also carries hidden copies of the head-and-neck and body colliders
  your character's hair uses, so the hair rests on her head and body instead of passing through them.
- It also lets SMP Hair Auto.esp give colliders to those hairs. (A hair an unpatched NPC wears still gets none, so no
  NPC's face is ever rebuilt by the game, which would make the face dark and the hair purple.)
- Nothing in your other mods is changed: everything goes into the SMP Hair Auto output mod.
- Keep the output mod BELOW the NPC and hair mods (a later mod wins). Start a fresh save or wait until the NPC reloads;
  RaceMenu is not needed for NPCs.
- The checkbox "Patch NPC faces (Creation Kit not needed)" is on by default. Untick it (or run the tool with
  --no-npc-faces) to leave NPC hair as it was in 1.1.x.
- What it skips, and says so in reports\npc-faces-<time>.json and in the window: NPCs without a baked face file, NPCs
  whose face comes from a template (another NPC), NPCs whose hair is also an extra part of another head part they wear,
  NPCs that already have physics hair, and faces in a format it does not know. Those NPCs keep their old hair.
- Run it again after you add or remove hair or NPC mods: earlier results are replaced, files no longer needed are removed.
- Command line: --no-npc-faces to skip the pass; --skip-mod <name> (repeatable) to leave a mod out of the scan, for
  example a mod holding faces you patched by hand.
MO2 setup traps (and what the tool does about them)
---------------------------------------------------
- Don't pre-create the output mod: not needed. If you did, a mod folder holding only MO2's meta.ini is used as is; a
  different mod named "SMP Hair Auto" is renamed aside after asking (never deleted).
- Mods or profiles folder moved (for example mods on another drive, profiles in %LOCALAPPDATA%\ModOrganizer\...): the
  folders are read from ModOrganizer.ini, so this works by itself. If the profile is still not found, the message lists
  the folders it tried; start the tool from MO2 or set the profile under "Change...".
- "Create files in mod instead of overwrite" or "Start in" set on the SMP Hair Auto executable: leave both empty. After
  converting, the window checks that the plugin and the meshes are together in the output mod, and looks in MO2's
  Overwrite folder and the other mods for files of this conversion; it names any it finds and says what to change.
- smp-hair-tool.exe not on MO2's Executables Blacklist: nothing runs until it is; the window shows the exact steps.

Crash or error?
---------------
Nothing should ever close silently: the window shows a dialog, and both the window and smp-hair-tool.exe write the full
details to %LOCALAPPDATA%\SMPHairAuto\logs\crash-*.txt. Please attach that file (and the latest convert-*.json from
%LOCALAPPDATA%\SMPHairAuto\reports) when reporting a problem.
- A custom head mesh (creature or SMP heads) with bones the skeleton lacks (MouthL, ...) no longer stops the conversion:
  the head collider ignores those bones, falls back to a simpler shape if it must, and the log says so.
- A single hair that cannot be converted is reported in the list and the report; the run goes on with the others.

Full rebuild (after a tool update)
----------------------------------
Close the game. Move everything inside <mods>\SMP Hair Auto somewhere outside the mods folder (a backup), then Scan and
Convert with "Overwrite existing output" on. Your BodySlide-built colliders live in your BodySlide output mod and are
picked up again by themselves. Re-pick the hairs in RaceMenu.

Uninstall
---------
1. Disable (or delete) the "SMP Hair Auto" mod in MO2 and untick SMP Hair Auto.esp. Your hair mods are untouched, so the
   original hair comes back. Re-pick the hair in RaceMenu on characters that used it.
2. Optional: delete the BodySlide-built files meshes\SMP Hair Auto\Collision\ from your BodySlide output mod.
3. Delete this folder, and %APPDATA%\SMPHairAuto and %LOCALAPPDATA%\SMPHairAuto (settings, reports, BSA cache).

Vortex (not tested yet)
-----------------------
Dashboard > Tools > "+" (Add Tool) > Target: SMPHairAuto.exe here. Run it from the dashboard. Choose "Data folder
(Vortex)" and point it at the game's Data folder. Put the output mod folder OUTSIDE Data, then install that folder as a
mod in Vortex (for example, zip it and drag the zip into Vortex). Reports from Vortex users are welcome.

Known issues
------------
- Short hairs are a weak spot: bobs can droop or move patchily; fine-tune the weights in Outfit Studio if needed.
- A few long hairs are flagged by Inspect (ropes starting just inside the head, pieces far from their chain); check them
  in game and repaint in Outfit Studio if they misbehave.
- Saved characters keep the hair's old extra parts: re-pick the hair in RaceMenu after converting or updating.
- NPC faces: an NPC with a template face, or whose hair is an extra part of another head part, is skipped; its hair
  stays without physics (listed in the report). Faces of NPCs that come from the vanilla BSA are patched too.
- Vortex is untested.
- Do not upload or share the output mod: it contains converted copies of other authors' hair.

Command line (smp-hair-tool.exe)
--------------------------------
smp-hair-tool version | scan | convert ... | inspect --out-mod <folder>  (smp-hair-tool with no arguments lists all).
--parallel, --workers <n>   Convert several hairs at once.
--no-short-hair             Skip short hair (the GUI passes this unless "Convert short hairs" is ticked).
--always-convert <file>     With --no-short-hair: hairs listed in the file are converted anyway.
--stress-test               Offline bend test on short hair (18 poses). Off by default.
--no-skull-roots, --length-cap   Older short-hair rigs.
--no-npc-faces              Do not patch NPC faces (the GUI passes this when "Patch NPC faces" is unticked).
--skip-mod <name>           Leave a mod out of everything (repeatable).

How the rig works (short version)
---------------------------------
- Long hair moves as a few big sheets (front left, front right, back); a long narrow tail (ponytail, braid, dreadlock)
  is a rope of its own, even when it is only a small part of the hair.
- A rope starts where it leaves the head; static rope hair follows what it lies on (the head at the skull, Spine2 below
  the neck joint).
- Short hair is rigged strand by strand and springs back to its rest shape (as KS's short hairs).
- Colliders: a head-and-neck collider generated from your head mesh, and BodySlide-built body colliders. Patched NPC faces
  carry hidden copies of them, so NPC hair collides too.

Files
-----
Settings:        %APPDATA%\SMPHairAuto\settings.json
Reports:         %LOCALAPPDATA%\SMPHairAuto\reports
BSA hair cache:  %LOCALAPPDATA%\SMPHairAuto\bsa-cache
Collider check:  after playing, Documents\My Games\Skyrim Special Edition\SKSE\hdtSMP64.log contains
                 "SkinSingleGeometry ... SMPA_HeadCollider" (SMPA_HeadColliderMale on a male character).

Living alongside KS Hairdos SMP
-------------------------------
No file of the output mod or the BodySlide folder shares a path with KS Hairdos SMP; collision shapes, tags, bones and
editor IDs of this tool all start with SMPA_. KS Hairdos SMP's own hairs are already SMP: the tool never touches them.
Converted hair meshes replace the original non-SMP mesh at its own path: keep "SMP Hair Auto" below the hair mods.

License and credits
-------------------
SMP Hair Auto is free software under the GNU General Public License v3 (LICENSE.txt); source code:
https://github.com/traugdor/SMP-Hair-Auto . It uses nifly by ousnius and NiflySharp by Steve Townsend (both GPL v3).
The body collision shapes in BodySlide\ are derived from KS Hairdos SMP's collision bodies and are included with the
permission of their author, ousnius (30 Nov 2026), under their own names and folders. No KS hair is included. See
NOTICE.txt.
