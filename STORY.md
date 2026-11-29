# Tarkov Survival — Story bible

Draft by Claude, November 24 2026. Tone: grounded military fiction, tense and lonely, rated M. No gore for its own sake,
no real-world extremist or political content. It uses Escape from Tarkov's setting (Norvinsk region, the city of
Tarkov, TerraGroup, the contract wars between USEC and BEAR) and does not contradict what the traders are in the game.

## The protagonist

- **Callsign: KESTREL.** A special-operations team leader on a private contract. Never named, never shown, so the
  player's own character (USEC or BEAR) fits: the team's employer is deliberately unclear ("the client"). Quiet,
  practical, more stubborn than brave. Speaks only in the short radio logs.
- **The team: KESTREL ACTUAL plus three.** HOLLOW (medic), BRANDT (comms), PIKE (point). They are not
  shown. The story never says that all of them are dead; it says that KESTREL cannot find them.

## What happened

1. **The operation.** During the contract wars, KESTREL's team was sent into the Norvinsk special economic zone to
   recover a sealed TerraGroup data cache from a site outside Tarkov before the region was locked down.
2. **It went wrong.** The site had already been emptied. The team was ambushed on the way out by a well-equipped
   force: not scavs, not the usual PMCs. Somebody knew the route.
3. **The extraction was cancelled.** The helicopter turned back over the woods: "Exfil scrubbed. Zone closed. You are
   on your own, Kestrel. Good luck." After that the client's channel went silent.
4. **The team was scattered.** In the night, PIKE went missing, HOLLOW stayed with a wounded BRANDT, and
   KESTREL went for help. By morning the rendezvous point was empty.
5. **Comms are dead.** The long-range radio was lost, and the satellite beacon has been blocked since the
   lockdown. KESTREL has no kit, no contract and no way home.

## Why KESTREL is stuck

The region is sealed. The checkpoints shoot on sight, the river crossings are watched, and every known extract belongs
to someone. The only people who can get anyone out are the traders, and they don't do favours. Passage out of
Norvinsk is bought with three things: **a place to stand** (a base of your own), **a name** (standing with the
people who run the zone), and **something they want** (rare items that are worth the risk to them).

## What the traders want (and how they see KESTREL)

They stay exactly who they are in Tarkov; the story only adds why they bother with a stranded operator.

- **Jaeger**: the hunter-survivalist. Tests whether KESTREL can live off the land ("A man who can't build a fire won't
  survive the walk out."). He offers no trust until KESTREL does.
- **Therapist**: the medic. She trades on need, not loyalty, but remembers who brought water and medicine when the
  clinics ran dry. She has heard about a wounded man called Brandt.
- **Prapor**: the former checkpoint quartermaster. He knows who closed the zone. Expensive information.
- **Peacekeeper**: the UN contact. He can arrange paperwork, if the price and the risk are right.
- **Skier**: the smuggler of the coast. He controls the boats, and he wants proof that KESTREL is worth smuggling.
- **Mechanic**: the engineer. He builds things and asks for parts; he respects people who build.
- **Ragman**: the clothier. Uniforms and disguises; nobody crosses a checkpoint looking like a contractor.
- **Fence**: the man who knows everything that changes hands. He sees KESTREL as a long-term investment.
- (Storyteller was removed from the camps on Nov 25; the radio thread he carried moves into the new quest storyline.)

## The way out (the final escape)

When KESTREL has a base, the standing of several traders and their rare items, the traders call in their favours. A
boat, a forged pass and a timetable come together at **the Lighthouse**: a night crossing along the coast, past the
water-treatment works and out of the zone. The escape point is a native Lighthouse extract, active only once the
milestones are met. KESTREL has to reach it alive.

## Intro (first spawn of a new Survival character)

Timed lines over a dark overlay, about 25 seconds, skippable, shown once per character and kept on the Story page:

> NORVINSK SPECIAL ECONOMIC ZONE. CONTRACT WARS, DAY 41.
> Recovery op: one TerraGroup data cache, one site, one night.
> The site was empty. Someone was waiting.
> "Exfil scrubbed. Zone closed. You are on your own, Kestrel."
> No team. No radio. No contract.
> The checkpoints shoot on sight. The traders don't do favours.
> Find a blade. Find wood. Build somewhere to sleep.
> Earn a name. Earn a way out.
> CALLSIGN KESTREL — STILL BREATHING.

## Story beats (short radio logs, unlocked by milestones)

Each is 2-3 lines, shown once as a notice and kept on the Story page.

1. **First bedroll** - "Day one. A roof, of sorts. If Hollow is out there, she'd laugh at the knots."
2. **First foundation and walls** - "Walls up. First night I slept more than an hour. Still no signal."
3. **First trader task done** - "They pay in roubles and suspicion. Fine. Both spend."
4. **First questline finished** - "Somebody on the coast says they heard a medic asking about a man called Kestrel."
5. **Standing with three traders** - "People nod now. Nobody trusts anybody here, but they know my face."
6. **Rare items, first one handed over** - "Skier looked at it like it was gold. Maybe it is. Maybe it buys a seat."
7. **Escape unlocked** - "Boat. Pass. Timetable. Lighthouse, after dark. Don't die on the last night."

## Ending (after the final escape)

A dark screen, the same skin as the intro, the payoff:

> The boat runs without lights. Behind you, the Lighthouse beam turns over the water.
> Nobody asks your name at the other side. Nobody needs to.
> Hollow's last message was three words: "Still holding. Come back."
> You made it out. That was never the whole job.

Then the **statistics** (days survived, structures built, trees felled, traders befriended, tasks finished, deaths)
and the **choice**:

- **CONTINUE**: back into the same world with everything kept and a permanent **ESCAPED** mark ("Kestrel came back
  for the others.").
- **END THE RUN**: the character's story is complete; the run's save and base are archived (never deleted) and a
  fresh Survival character can be started. Asks for confirmation; nothing changes until confirmed.

## The campaign (Nov 25 2026)
The 150-task campaign "Still Breathing" (STORY-CAMPAIGN.md, built by `tools/build_campaign_150.py`) tells the story in
five acts across eight traders; the escape needs every one of its tasks finished, on top of the conditions below.

## As built (Nov 24 2026)

- Thresholds (Core `MilestoneRules`): a place to stand = 1 bedroll, 2 foundations (triangles count), 4 walls (window
  walls count), 1 door; a name = 3 traders at standing 0.20; something they want = 1 rare item carried (LEDX, graphics
  card, physical bitcoin, golden rooster, Tetriz, Roler). Beat 4 = 5 tasks finished; beat 5 = 3 traders at 0.10.
- Beat 6 reads "Found something Skier would look at like gold" because the item is carried, not handed over.
- The boat is the native Lighthouse extract `Shorl_free` (Path to Shoreline; fallback `Coastal_South_Road`), 8 m,
  21:00-05:00 game time, 10 s hold. The player takes no damage while the ending plays.
- Counters kept per character in `config/TarkovSurvival/story/<id>.txt`: time in the world, trees felled, deaths
  (counted from this update on).

## Rules for writing more

- Short lines. Radio-log voice, no exposition dumps.
- Traders speak as they do in the game; the story never contradicts their roles or deaths.
- No real-world groups, flags or politics; the conflict is the in-world contract wars only.
- Violence is implied, not described.
