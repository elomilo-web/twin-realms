# Generates data/skilltree.json (the base passive tree) and data/skilltree_adv.json (the advanced tree, A-15).
#   powershell -File tools/gen_tree.ps1
# BASE: 23 wedges around a centre: one per class (18, each with its own start, free for that class) and five themed branches open
# to everyone (their first node is a "branch" node that costs a point). Each wedge has an outward path to a notable and a keystone,
# two notable clusters (wheels), an inward path to a shared inner ring, and a bridge to the next wedge with a hybrid notable in the
# middle, so builds can mix any neighbours and reach far ones through the ring and the centre.
# ADVANCED: one path of 13 nodes per base wedge (Mage -> Archmage ...): a gate node, a spine of smalls, three notables (class skill
# upgrades, a passive, a pact with a price) and a capstone. Rules for opening it are in the file's "unlock" (read by TreeDb).
# Every stat key used here must be read by the game (TreeDb.Known lists them; skill_*, school_* and form_* keys are added on load).
# Changing the layout changes node ids: bump $version, and every hero gets all tree points back on load (Game.Load).
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$version = 5   # 2026-12-06 web of class circles; 4 = 2026-12-06: nine new classes (every hero's tree points are refunded on load)
$RS = 2.36   # 31 wedges (was 1.75 for 23, 1 for 13): every radius grows so the wedges keep their width
$RA = 1.35   # the advanced tree's radii grow the same way (31 wedges instead of 23)

$classes = @("warrior","gladiator","berserker","werewolf","boxer","samurai","ninja","lancer","monk","rogue","wayfarer","assassin","vampire","fortune","warlock","demon","necromancer","summoner","chronomancer","technomancer","mage","elementalist","shaman","druid","shapeshifter","bard","angel","cleric","paladin","spellblade","warden")
$themed = @("gladiator","wayfarer","fortune","shapeshifter")   # (the Elementalist became a class 2026-12-06)   # not classes: open to all, no free start
$names = @{ warrior="Warrior"; berserker="Berserker"; lancer="Lancer"; rogue="Ranger"; assassin="Assassin"; warlock="Warlock"; necromancer="Necromancer"; mage="Mage"; druid="Druid"; cleric="Cleric"; paladin="Paladin"; spellblade="Spellblade"; warden="Warden"
  monk="Monk"; bard="Bard"; shaman="Shaman"; samurai="Samurai"; chronomancer="Chronomancer"; gladiator="Gladiator"; wayfarer="Wayfarer"; fortune="Fortune Seeker"; elementalist="Elementalist"; shapeshifter="Shapeshifter"
  vampire="Vampire"; werewolf="Werewolf"; ninja="Ninja"; technomancer="Technomancer"; summoner="Summoner"; boxer="Boxer"; angel="Angel"; demon="Demon" }
$branchDesc = @{ gladiator="A themed path open to every class: power attacks, finishers and grit."; wayfarer="A themed path open to every class: speed, stamina and the road."
  fortune="A themed path open to every class: luck, gold and lucky strikes."; elementalist="A themed path open to every class: fire, frost and lightning together."; shapeshifter="A themed path open to every class: stronger, longer animal and spirit forms." }
# 2026-12-05 number scale (scripts/DamageMath.cs, docs/STAT_MATH.md): the numbers below are written on the old scale; absolute keys are x0.4 here
$absKeys = @('hp','def','mr','armorPen','magicPen','regenHp','magToDmg','magToBow','strToBow')
function M { $o = [ordered]@{}; for ($i = 0; $i -lt $args.Count; $i += 2) { $v = $args[$i + 1]; if ($v -is [string]) { $v = [double]::Parse($v, [Globalization.CultureInfo]::InvariantCulture) }; if ($absKeys -contains [string]$args[$i]) { $v = [math]::Round([double]$v * 0.4, 3) }; $o[[string]$args[$i]] = $v }; return $o }   # (M def 25 move -5): negative numbers arrive as text
$Theme = @{
 warrior     = @{ col="#e0584a"; small=@((M meleeP 4),(M hp 14),(M def 4),(M block 3)); nots=@(@("Shield Wall",(M block 10 def 10)),@("Veteran",(M hpP 8 def 6)),@("Sword Master",(M swordP 15 aspd 5))); key=@("Unbreakable",(M def 25 block 15 tenacity 30 move -5)) }
 berserker   = @{ col="#c23a1e"; small=@((M meleeP 5),(M aspd 3),(M hp 10),(M greatswordP 6)); nots=@(@("Bloodlust",(M leech 1.5 meleeP 10)),@("Savage Edge",(M critD 20 greatswordP 10)),@("Battle Trance",(M aspd 8 powerP 20))); key=@("Blood Rage",(M rage 1.5 meleeP 15 hpP -10)) }
 lancer      = @{ col="#4a7ac8"; small=@((M reach 4),(M knockP 6),(M spearP 6),(M meleeP 3)); nots=@(@("Long Reach",(M reach 12 spearP 10)),@("Launcher",(M finisherUp 3 finisherP 15)),@("Skirmisher",(M move 6 evade 4))); key=@("Skewer",(M reach 20 finisherUp 4 knockP 30 finisherP 20)) }
 rogue       = @{ col="#4ad070"; small=@((M rangedP 5),(M crit 1),(M move 2),(M evade 1.5)); nots=@(@("Eagle Eye",(M rangedP 12 crit 3)),@("Fleet Foot",(M move 8 evade 5)),@("Piercing Shots",(M pierce 1 armorPen 6))); key=@("Hawk Eye",(M multi 1 rangedP 10)) }
 assassin    = @{ col="#8a8aa8"; small=@((M crit 1.2),(M critD 6),(M daggerP 6),(M poisonP 5)); nots=@(@("Ambush",(M critD 25 crit 3)),@("Venomous",(M poisonChance 10 poisonP 15)),@("Shadow Dance",(M evade 6 aspd 6))); key=@("Death Mark",(M critD 50 crit 6 hpP -10)) }
 warlock     = @{ col="#b04ad0"; small=@((M statusP 5),(M shadowP 5),(M fireP 5),(M magicPen 2)); nots=@(@("Hexer",(M statusP 15 burnChance 8)),@("Withering",(M shadowP 12 magicPenP 8)),@("Soul Fire",(M fireP 12 burnP 20))); key=@("Plague Lord",(M statusP 40 poisonP 30 poisonChance 10)) }
 necromancer = @{ col="#8a3a8a"; small=@((M shadowP 5),(M leech 0.4),(M mp 10),(M mr 3)); nots=@(@("Grave Pact",(M leech 2 shadowP 10)),@("Bone Armor",(M def 10 mr 8)),@("Dark Ritual",(M cdr 6 shadowP 8))); key=@("Soul Eater",(M leech 3 shadowP 20 regenHp -1)) }
 mage        = @{ col="#5a86ff"; small=@((M spellP 5),(M mp 12),(M regenMp 0.4),(M cdr 1.5)); nots=@(@("Arcane Mind",(M spellP 12 mpP 8)),@("Elemental Focus",(M fireP 8 frostP 8 lightningP 8)),@("Quick Casting",(M castSpd 10 cdr 5))); key=@("Mana Shield",(M manaShield 1 mpP 20)) }
 druid       = @{ col="#3aa04a"; small=@((M poisonP 5),(M regenHp 0.5),(M thorns 2),(M hp 10)); nots=@(@("Call of the Pack",(M form_wolf 1 thorns 8 def 6)),@("Tusk and Hide",(M form_boar 1 regenHp 2 healP 10)),@("Wild Venom",(M poisonChance 8 poisonP 12))); key=@("Wild Growth",(M regenHp 3 thorns 15 poisonP 15 aoeP 10)) }
 cleric      = @{ col="#e8d880"; small=@((M healP 5),(M holyP 5),(M mp 10),(M res_shadow 3)); nots=@(@("Blessed",(M healP 15 regenHp 1)),@("Radiance",(M holyP 12 aoeP 8)),@("Sanctuary",(M res_shadow 10 res_fire 6 res_frost 6))); key=@("Divine Grace",(M healP 40 holyP 10 mpP 10)) }
 paladin     = @{ col="#f0c040"; small=@((M holyP 4),(M def 4),(M maceP 6),(M block 2)); nots=@(@("Righteous",(M holyP 10 maceP 10)),@("Aegis",(M block 10 mr 10)),@("Zealot",(M finisherStun 0.3 finisherP 15))); key=@("Undying",(M undying 1 holyP 10)) }
 spellblade  = @{ col="#9a6ae0"; small=@((M magToDmg 0.08),(M spellP 3),(M meleeP 3),(M lightningP 4)); nots=@(@("Runeblade",(M magToDmg 0.3 swordP 8)),@("Storm Edge",(M lightningP 12 chain 1)),@("Battle Mage",(M spellP 8 meleeP 8))); key=@("Spellsword",(M magToDmg 0.8 cleave 1 mcost 10)) }
 warden      = @{ col="#8a9a4a"; small=@((M hp 12),(M axeP 6),(M bleedP 6),(M armorPen 2)); nots=@(@("Iron Hide",(M def 12 hpP 6)),@("Hamstring",(M bleedChance 10 bleedP 15)),@("Sunder",(M armorPenP 12 axeP 8))); key=@("Iron Fortress",(M def 30 res_fire 10 res_frost 10 res_lightning 10 res_poison 10 res_shadow 10 move -6)) }
 # ---- A-15: the five classes that had no path of their own
 monk        = @{ col="#e09040"; small=@((M unarmedP 6),(M evade 1.2),(M aspd 2.5),(M regenMp 0.4)); nots=@(@("Iron Palm",(M unarmedP 18 finisherStun 0.3)),@("Flowing Water",(M evade 6 move 5)),@("Inner Fire",(M regenMp 1.5 regenHp 1.5 tenacity 10))); key=@("Empty Hand",(M unarmedP 45 aspd 12 evade 6 def -15 block -20)) }
 bard        = @{ col="#e060a0"; small=@((M castSpd 3),(M healP 4),(M allP 1.5),(M goldP 4)); nots=@(@("Rousing Chorus",(M allP 5 aspd 5)),@("Soothing Verse",(M healP 15 regenHp 1)),@("Perfect Pitch",(M castSpd 10 cdr 5))); key=@("Crescendo",(M allP 10 castSpd 20 healP 20 hpP -10)) }
 shaman      = @{ col="#4ac0c0"; small=@((M lightningP 5),(M mp 10),(M healP 4),(M regenMp 0.4)); nots=@(@("Spirit Walk",(M form_wisp 1 healP 10 regenMp 1)),@("Storm Totem",(M lightningP 12 chain 1)),@("Ember Spirit",(M form_ember 1 fireP 10 burnChance 6))); key=@("Spirit Conduit",(M lightningP 25 chain 2 healP 20 mcost 18)) }
 samurai     = @{ col="#c8323c"; small=@((M katanaP 6),(M critD 5),(M aspd 2),(M tenacity 3)); nots=@(@("Iaijutsu",(M katanaP 15 crit 3)),@("Zanshin",(M tenacity 15 evade 4)),@("Tameshigiri",(M critD 25 armorPenP 8))); key=@("One Cut",(M katanaP 25 critD 60 crit 5 aspd -12)) }
 chronomancer= @{ col="#70c8e8"; small=@((M cdr 1.5),(M castSpd 3),(M mp 10),(M move 1.5)); nots=@(@("Borrowed Seconds",(M cdr 6 castSpd 8)),@("Slow Field",(M chillChance 10 statusP 15)),@("Foresight",(M evade 5 crit 3))); key=@("Stolen Hours",(M cdr 15 castSpd 20 move 8 mpP -20)) }
 # ---- A-15: five themed branches
 gladiator   = @{ col="#d08a3a"; small=@((M powerP 5),(M finisherP 5),(M tenacity 3),(M st 8)); nots=@(@("Showman",(M powerP 20 knockP 15)),@("Arena Veteran",(M tenacity 15 hpP 6)),@("Finishing Blow",(M finisherP 25 finisherStun 0.3))); key=@("Crowd Favourite",(M powerP 40 finisherP 30 tenacity 20 healIn -25)) }
 wayfarer    = @{ col="#5ab0a0"; small=@((M move 1.5),(M st 10),(M jumpP 4),(M swimP 6)); nots=@(@("Trailblazer",(M move 6 climbP 20 st 20)),@("Deep Lungs",(M breathP 40 swimP 25)),@("Horse Lord",(M rideP 20 xpP 6))); key=@("Wanderer",(M move 12 st 40 jumpP 25 xpP 10 hpP -8)) }
 fortune     = @{ col="#e8c84a"; small=@((M goldP 5),(M luck 1),(M crit 1),(M xpP 2)); nots=@(@("Lucky Find",(M luck 4 goldP 15)),@("Sharp Eye",(M crit 4 critD 15)),@("Quick Study",(M xpP 12 cdr 3))); key=@("Gambler's Luck",(M luck 10 goldP 40 crit 8 def -12 mr -12)) }
 # ---- 2026-12-06: the nine new classes (the three notables are the three paths; they raise the class skills of that path and the class keys cls_*)
 elementalist= @{ col="#f07838"; small=@((M fireP 4),(M frostP 4),(M lightningP 4),(M magicPen 2)); nots=@(@("Pyre",(M fireP 12 burnChance 10 skill_magmaeruption 1 skill_elementbolt 1)),@("Rime",(M frostP 12 chillChance 12 skill_glacialspike 1 skill_earthbulwark 1)),@("Tempest",(M lightningP 12 shockChance 10 skill_thunderstorm 1 cls_resGain 15))); key=@("Prismatic Core",(M fireP 22 frostP 22 lightningP 22 magicPenP 10 skill_elementalavatar 1 cls_resGain 25 res_fire -15 res_frost -15 res_lightning -15)) }
 vampire     = @{ col="#c01830"; small=@((M leech 0.4),(M shadowP 5),(M rapierP 6),(M evade 1.2)); nots=@(@("Sanguine Lord",(M leech 2 skill_bloodlash 1 skill_sanguineburst 1 cls_resGain 15)),@("Nightstalker",(M evade 6 move 4 skill_mistform 1 skill_batswarm 1)),@("Elder Blood",(M cls_formDur 25 cls_formP 15 skill_nightlord 1 skill_crimsonfeast 1))); key=@("Eternal Hunger",(M leech 4 cls_resP 40 shadowP 20 healIn -30 res_holy -20)) }
 werewolf    = @{ col="#a0703a"; small=@((M clawsP 6),(M meleeP 4),(M hp 12),(M bleedP 5)); nots=@(@("Alpha",(M skill_bloodhowl 1 skill_packcall 1 cls_minionP 20 tenacity 10)),@("Feral",(M bleedChance 10 aspd 5 skill_rendingclaws 1 skill_feralfrenzy 1)),@("Moonbound",(M cls_formDur 25 cls_formP 15 skill_moonform 1 skill_savagebite 1))); key=@("Curse of the Moon",(M cls_resGain 40 cls_resP 30 meleeP 15 mr -15 def -10)) }
 ninja       = @{ col="#d84a6a"; small=@((M daggerP 6),(M crit 1.2),(M evade 1.2),(M kunaiP 6)); nots=@(@("Shadow",(M stealthP 30 critD 20 skill_shadowfang 1 skill_vanish 1)),@("Jutsu",(M fireP 12 cls_resGain 15 skill_dragonflame 1 skill_smokebomb 1)),@("Clan",(M cls_minionP 20 skill_shadowclone 1 skill_shuriken 1 skill_bodyflicker 1))); key=@("Way of the Shinobi",(M crit 8 critD 40 cls_resMax 40 hpP -12)) }
 technomancer= @{ col="#f0a030"; small=@((M lightningP 5),(M spellP 3),(M def 4),(M maceP 6)); nots=@(@("Mechanist",(M cls_formDur 25 cls_formP 15 def 8 skill_mechpilot 1 skill_forcefield 1)),@("Engineer",(M cls_minionP 20 skill_gatlingturret 1 skill_attackdrones 1)),@("Arcwright",(M lightningP 12 cls_resGain 15 skill_arcblaster 1 skill_rocketbarrage 1 skill_overclock 1))); key=@("Overdrive",(M cls_resMax 50 cls_resP 40 spellP 15 castSpd 10 res_fire -20)) }
 summoner    = @{ col="#a080ff"; small=@((M cls_minionP 4),(M spellP 3),(M mp 12),(M shadowP 4)); nots=@(@("Beastcaller",(M cls_minionCap 1 skill_spiritwolves 1 skill_summongolem 1)),@("Pactbinder",(M fireP 12 skill_summonimp 1 skill_callphoenix 1)),@("Soulweaver",(M cls_minionP 20 shadowP 10 skill_empowerminions 1 skill_souldetonation 1 skill_soulbolt 1))); key=@("Legion",(M cls_minionCap 2 cls_minionP 30 spellP -15 hpP -10)) }
 boxer       = @{ col="#ff6a3a"; small=@((M unarmedP 6),(M aspd 2.5),(M evade 1.2),(M hp 10)); nots=@(@("Slugger",(M powerP 15 knockP 15 skill_haymaker 1 skill_uppercut 1)),@("Out-Boxer",(M move 5 evade 6 skill_slipstep 1 skill_lunginghook 1)),@("Counter-Puncher",(M thorns 15 block 8 skill_counterguard 1 skill_onetwo 1))); key=@("Heavyweight",(M unarmedP 35 cls_resP 40 hpP 10 skill_hundredfists 1 aspd -8)) }
 angel       = @{ col="#f8e8a0"; small=@((M holyP 5),(M healP 4),(M spearP 6),(M jumpP 4)); nots=@(@("Seraph",(M jumpP 30 move 5 skill_wingburst 1 skill_seraphdive 1)),@("Mercy",(M healP 15 cls_resGain 15 skill_seraphmend 1 skill_divineshield 1)),@("Judicator",(M holyP 12 judgedChance 10 skill_judgement 1 skill_lightjavelin 1))); key=@("Ascendant",(M cls_formDur 40 cls_formP 25 skill_ascension 1 holyP 15 res_shadow -15)) }
 demon       = @{ col="#c83018"; small=@((M fireP 5),(M leech 0.4),(M scytheP 6),(M hp 10)); nots=@(@("Hellfire",(M fireP 12 burnChance 10 skill_hellfireorb 1 skill_brimstonerain 1)),@("Pactmaker",(M leech 1.5 cls_resGain 20 skill_infernalpact 1 skill_hellfireslash 1 skill_hellchain 1)),@("Archfiend",(M cls_formDur 25 cls_formP 15 skill_demonform 1 skill_abyssaleruption 1))); key=@("Lord of the Pit",(M fireP 25 shadowP 25 cls_resP 40 healIn -25 res_holy -25)) }
 shapeshifter= @{ col="#b08a50"; small=@((M formP 5),(M formDurP 6),(M hp 12),(M move 1.5)); nots=@(@("Stag's Grace",(M form_stag 1 move 4 jumpP 15)),@("Second Skin",(M formDurP 25 formCdr 15)),@("Predator",(M formP 15 crit 3))); key=@("Feral Heart",(M formP 40 formDurP 50 formCdr 20 spellP -20 mcost 15)) }
}
$generic = @((M hp 10),(M allP 2),(M mp 8),(M def 3),(M st 8),(M mr 3),(M res_fire 4),(M res_frost 4),(M res_lightning 4),(M res_poison 4),(M res_shadow 4),(M critD 4),(M xpP 2),(M skillP 3),(M aoeP 3),(M armorPen 1),(M magicPen 1),(M tenacity 3),(M cdr 1))
$keyName = @{ meleeP="Might"; hp="Vigor"; def="Toughness"; block="Guard"; aspd="Haste"; greatswordP="Greatblade"; reach="Reach"; knockP="Impact"; spearP="Spearwork"; rangedP="Marksman"; crit="Precision"; move="Swiftness"; evade="Evasion"; critD="Cruelty"; daggerP="Knifework"; poisonP="Toxins"; statusP="Affliction"; shadowP="Darkness"; fireP="Flame"; magicPen="Arcane Edge"; leech="Thirst"; mp="Wisdom"; mr="Warding"; spellP="Sorcery"; regenMp="Clarity"; cdr="Focus"; regenHp="Renewal"; thorns="Brambles"; healP="Mercy"; holyP="Light"; res_shadow="Shadow Ward"; maceP="Maceplay"; magToDmg="Rune Edge"; lightningP="Storm"; axeP="Axemanship"; bleedP="Laceration"; armorPen="Piercing"; allP="Power"; st="Endurance"; res_fire="Fire Ward"; res_frost="Frost Ward"; res_lightning="Storm Ward"; res_poison="Poison Ward"; xpP="Learning"; skillP="Technique"; aoeP="Reach of Spells"; tenacity="Tenacity"
  unarmedP="Open Palm"; castSpd="Tempo"; goldP="Coin"; katanaP="Bladework"; powerP="Heavy Hand"; finisherP="Flourish"; jumpP="Spring"; swimP="Stroke"; luck="Fortune"; frostP="Frost"; formP="Fang and Claw"; formDurP="Deep Change"; bowP="Bowcraft"; rapierP="Fencing"; clawsP="Claws"; kunaiP="Kunai"; scytheP="Reaping"; cls_minionP="Command" }

$nodes = New-Object System.Collections.ArrayList
$adj = @{}
function Add-Node($x, $y, $type, $name, $mods, $col, $arm, $desc = "") {
  $id = $nodes.Count
  $n = [ordered]@{ id=$id; x=[math]::Round($x,1); y=[math]::Round($y,1); type=$type; name=$name; mods=$mods; col=$col; arm=$arm }
  if ($desc) { $n.desc = $desc }
  [void]$nodes.Add($n)
  $adj[$id] = New-Object System.Collections.Generic.HashSet[int]
  return $id
}
function Link($a, $b) { [void]$adj[$a].Add($b); [void]$adj[$b].Add($a) }
function P($r, $deg) { $rad = $deg * [math]::PI / 180; return @(([math]::Cos($rad) * $r), ([math]::Sin($rad) * $r)) }
function SmallName($mods) { $k = @($mods.Keys)[0]; if ($keyName.ContainsKey($k)) { return $keyName[$k] } return $k }

# ------------------------------------------------------------------ base tree (2026-12-06: a web of class circles)
# The owner: "don't connect all classes to one circle in the skill tree; have core classes and then web to more circles of classes; the
# tree should be bigger". A hub in the middle; a ring of seven CORE class circles around it (a spoke to the hub each, bridges between
# neighbours); each core webs out to the circles of its related classes (a link path from the core's circle); the related circles are
# bridged to their neighbours (in the family and across families) so cross-class builds stay open.
# Every circle: the class start (a themed path's entry for the four themed circles) in the middle, an inner ring of 8, an outer ring of 16
# holding the three PATH notables, a spur of four smalls from each path notable ending in its Mastery, and the keystone beyond the middle
# path's Mastery. Bridges and links: hybrid smalls with a "Path of A and B" notable in the middle.
$families = [ordered]@{
  warrior = @("gladiator", "berserker", "samurai", "lancer")
  monk    = @("boxer", "werewolf")
  rogue   = @("assassin", "ninja", "wayfarer", "fortune")
  mage    = @("spellblade", "elementalist", "chronomancer", "technomancer")
  druid   = @("warden", "shaman", "shapeshifter")
  cleric  = @("paladin", "angel", "bard")
  warlock = @("necromancer", "summoner", "vampire", "demon")
}
$classes = @(); foreach ($f in $families.Keys) { $classes += $f; $classes += $families[$f] }   # (the advanced tree below lays its wedges out in this order)
$n = $classes.Count; $d = 360.0 / $n
$RC = 2600; $RK = @(5200, 6500)   # the core circles' distance from the hub; the related circles' (alternating, so neighbours do not overlap)
$clusters = New-Object System.Collections.ArrayList
$origin = Add-Node 0 0 "hub" "Heart of the Rift" (M allP 6 hpP 4) "#e3b04b" ""
$starts = [ordered]@{}; $gi = 0; $circ = @{}
function Gen { $m = $generic[$script:gi % $generic.Count]; $script:gi++; return $m }
function Circle($c, $cx, $cy, $core) {
  $th = $Theme[$c]; $col = $th.col; $si = 0
  $face = [math]::Atan2(-$cy, -$cx) * 180 / [math]::PI   # towards the hub
  if ($themed -contains $c) { $s = Add-Node $cx $cy "branch" $names[$c] (M allP 2) $col $c $branchDesc[$c] } else { $s = Add-Node $cx $cy "start" $names[$c] ([ordered]@{}) $col $c; $script:starts[$c] = $s }
  $inner = @()
  for ($k = 0; $k -lt 8; $k++) { $an = ($face + $k * 45 + 22.5) * [math]::PI / 180; $m = $th.small[$si++ % 4]; $x = Add-Node ($cx + [math]::Cos($an) * 170) ($cy + [math]::Sin($an) * 170) "small" (SmallName $m) $m $col $c; $inner += $x; Link $s $x }
  for ($k = 0; $k -lt 8; $k += 2) { Link $inner[$k] $inner[$k + 1] }
  $notAt = $(if ($core) { @{ 4 = 0; 8 = 1; 12 = 2 } } else { @{ 5 = 0; 8 = 1; 11 = 2 } })
  $outer = @()
  for ($k = 0; $k -lt 16; $k++) {
    $an = ($face + $k * 22.5) * [math]::PI / 180; $px = $cx + [math]::Cos($an) * 340; $py = $cy + [math]::Sin($an) * 340
    if ($notAt.ContainsKey($k)) { $nt = $th.nots[$notAt[$k]]; $x = Add-Node $px $py "notable" $nt[0] $nt[1] $col $c }
    else { $m = $th.small[$si++ % 4]; $x = Add-Node $px $py "small" (SmallName $m) $m $col $c }
    $outer += $x
  }
  for ($k = 0; $k -lt 16; $k++) { Link $outer[$k] $outer[($k + 1) % 16] }
  for ($k = 0; $k -lt 8; $k++) { Link $inner[$k] $outer[(2 * $k + 1) % 16] }
  foreach ($k in @($notAt.Keys)) {
    $j = $notAt[$k]; $an = ($face + $k * 22.5) * [math]::PI / 180; $prev = $outer[$k]
    foreach ($st in 1..4) { $m = $th.small[($j + $st) % 4]; $x = Add-Node ($cx + [math]::Cos($an) * (340 + 80 * $st)) ($cy + [math]::Sin($an) * (340 + 80 * $st)) "small" (SmallName $m) $m $col $c; Link $prev $x; $prev = $x }
    $mm = [ordered]@{}; foreach ($src in $th.small[$j], $th.small[($j + 1) % 4]) { foreach ($kk in @($src.Keys)) { $mm[$kk] = [math]::Round(([double]$mm[$kk] + 2.5 * $src[$kk]), 2) } }
    $ms = Add-Node ($cx + [math]::Cos($an) * 750) ($cy + [math]::Sin($an) * 750) "notable" ($th.nots[$j][0] + " Mastery") $mm $col $c; Link $prev $ms
    if ($j -eq 1) {
      $m = $th.small[0]; $x1 = Add-Node ($cx + [math]::Cos($an) * 840) ($cy + [math]::Sin($an) * 840) "small" (SmallName $m) $m $col $c; Link $ms $x1
      $ks = Add-Node ($cx + [math]::Cos($an) * 950) ($cy + [math]::Sin($an) * 950) "key" $th.key[0] $th.key[1] $col $c; Link $x1 $ks
    }
  }
  [void]$script:clusters.Add([ordered]@{ id = $c; name = $names[$c]; x = [math]::Round($cx, 1); y = [math]::Round($cy, 1); r = 400; col = $col; core = [bool]$core })
  $script:circ[$c] = $outer
}
function NearSmall($c, $tx, $ty) {
  $best = -1; $bd = 1e18
  foreach ($o in $circ[$c]) { $nd = $nodes[$o]; if ($nd.type -ne "small") { continue }; $dd = ($nd.x - $tx) * ($nd.x - $tx) + ($nd.y - $ty) * ($nd.y - $ty); if ($dd -lt $bd) { $bd = $dd; $best = $o } }
  return $best
}
# a path of nodes from a to b (hybrid smalls with a hybrid notable in the middle; generic smalls for the hub's spokes)
function Bridge($a, $b, $ca, $cb, $generic_) {
  $na = $nodes[$a]; $nb = $nodes[$b]; $len = [math]::Sqrt(($nb.x - $na.x) * ($nb.x - $na.x) + ($nb.y - $na.y) * ($nb.y - $na.y))
  $steps = [math]::Max(3, [int][math]::Round($len / 240)); $mid = [int][math]::Ceiling($steps / 2); $prev = $a
  for ($s = 1; $s -le $steps; $s++) {
    $f = $s / ($steps + 1); $x = $na.x + ($nb.x - $na.x) * $f; $y = $na.y + ($nb.y - $na.y) * $f
    if ($generic_) { $m = Gen; $id = Add-Node $x $y "small" (SmallName $m) $m "#b8b0a0" "" }
    elseif ($s -eq $mid) {
      $mods = [ordered]@{}; foreach ($src in $Theme[$ca].small[0], $Theme[$cb].small[0], $Theme[$ca].small[1]) { foreach ($kk in @($src.Keys)) { $mods[$kk] = [math]::Round(([double]$mods[$kk] + 2 * $src[$kk]), 2) } }
      $id = Add-Node $x $y "notable" ("Path of " + $names[$ca] + " and " + $names[$cb]) $mods "#e3b04b" "hybrid"
    }
    else { $th = $(if ($f -lt .5) { $Theme[$ca] } else { $Theme[$cb] }); $m = $th.small[$s % 4]; $id = Add-Node $x $y "small" (SmallName $m) $m "#d8c890" "hybrid" }
    Link $prev $id; $prev = $id
  }
  Link $prev $b
}
function Join-Circles($ca, $cb) {
  $A = $clusters | Where-Object { $_.id -eq $ca }; $B = $clusters | Where-Object { $_.id -eq $cb }
  Bridge (NearSmall $ca $B.x $B.y) (NearSmall $cb $A.x $A.y) $ca $cb $false
}
# the circles
$cores = @($families.Keys); $nc = $cores.Count; $sector = 360.0 / $nc
for ($i = 0; $i -lt $nc; $i++) {
  $c = $cores[$i]; $A = -90 + $i * $sector; $p = P $RC $A; Circle $c $p[0] $p[1] $true
  $kids = $families[$c]; $kn = $kids.Count
  for ($k = 0; $k -lt $kn; $k++) { $an = $A + (($k + .5) / $kn - .5) * $sector * .9; $p = P $RK[$k % 2] $an; Circle $kids[$k] $p[0] $p[1] $false }
}
# spokes to the hub, the core ring, the links out to each family, and the bridges between related circles
for ($i = 0; $i -lt $nc; $i++) {
  $c = $cores[$i]; Bridge $origin (NearSmall $c 0 0) "" $c $true
  Join-Circles $c $cores[($i + 1) % $nc]
  $kids = $families[$c]
  foreach ($k in $kids) { Join-Circles $c $k }
  for ($k = 0; $k + 1 -lt $kids.Count; $k++) { Join-Circles $kids[$k] $kids[$k + 1] }
  $next = $families[$cores[($i + 1) % $nc]]; Join-Circles $kids[$kids.Count - 1] $next[0]
}foreach ($nd in $nodes) { $nd.adj = @($adj[$nd.id] | Sort-Object) }
$flags = [ordered]@{
  cleave = "Power attacks and combo finishers strike every enemy around you."; multi = "Bows loose three arrows at once, each for 55% damage."; pierce = "Arrows and magic bolts pass through enemies."
  manaShield = "35% of damage you take is paid from your mana first."; undying = "Once every 3 minutes, a killing blow leaves you at 30% health instead."; rage = "You deal up to 50% more damage per point the more health you are missing."
}
$out = [ordered]@{ _help = "Generated by tools/gen_tree.ps1 (edit that, then run it). starts = class -> start node (free for that class). Types: start, branch (a themed path's first node: costs a point), small, notable, key (keystone), hub. Mods use the stat keys in docs/STATS.md. rings = radii of the faint background circles. The advanced tree is data/skilltree_adv.json."
  version = $version; rings = @(); clusters = $clusters; starts = $starts; flags = $flags; nodes = $nodes }
$json = $out | ConvertTo-Json -Depth 6 -Compress
[IO.File]::WriteAllText((Join-Path $root "data\skilltree.json"), $json, (New-Object Text.UTF8Encoding $false))
"base nodes: $($nodes.Count)"

# ------------------------------------------------------------------ advanced tree (A-15)
# id, name, base wedge, description, gate mods, three small kinds, then four named nodes: skills (class skill upgrades), passive, pact (a
# price), capstone. Small names come from $keyName.
$Adv = @(
 @{ id="warlord"; n="Warlord"; base="warrior"; d="The Warrior who leads the line: heavier blows that sweep the whole fight."; gate=(M meleeP 6 def 6); small=@((M meleeP 5),(M hp 20),(M block 4))
    a=@("Veteran's Drill",(M skill_cleave 1 skill_shieldbash 1 skill_taunt 1)); b=@("Banner of Iron",(M def 20 hpP 8 tenacity 15)); c=@("No Retreat",(M meleeP 25 powerP 25 move -8)); k=@("Warlord",(M cleave 1 meleeP 20 hpP 12 block 15 aspd -8)) }
 @{ id="champion"; n="Champion"; base="gladiator"; d="The Gladiator the crowd came for: crushing power attacks and finishers nothing interrupts."; gate=(M powerP 10 st 15); small=@((M powerP 6),(M finisherP 6),(M tenacity 4))
    a=@("Signature Moves",(M school_attack 1)); b=@("Roar of the Crowd",(M finisherStun 0.5 finisherUp 2 knockP 25)); c=@("Glory or Death",(M critD 40 powerP 30 def -20)); k=@("Champion of the Sands",(M powerP 50 finisherP 40 ccImmune 1 healIn -30)) }
 @{ id="juggernaut"; n="Juggernaut"; base="berserker"; d="The Berserker who cannot be stopped: fury that feeds on wounds."; gate=(M meleeP 8 hp 20); small=@((M meleeP 6),(M aspd 3),(M greatswordP 8))
    a=@("Endless Whirl",(M skill_whirlwind 2 skill_leap 1 skill_warcry 1)); b=@("Blood Frenzy",(M leech 2.5 aspd 10)); c=@("Pain Is Fuel",(M rage 0.5 meleeP 15 healIn -25)); k=@("Juggernaut",(M rage 1 ccImmune 1 meleeP 25 def -25)) }
 @{ id="kensei"; n="Kensei"; base="samurai"; d="The Samurai as sword saint: one perfect cut at a time."; gate=(M katanaP 8 crit 2); small=@((M katanaP 6),(M critD 6),(M aspd 3))
    a=@("Sword Saint's Forms",(M skill_iaido 2 skill_crescentslash 1 skill_thousandcuts 1)); b=@("Mind Like Water",(M tenacity 20 evade 6 cdr 5)); c=@("Glass Edge",(M critD 50 crit 6 hpP -12)); k=@("Kensei",(M katanaP 35 crit 10 armorPenP 25 finisherP 30 block -30)) }
 @{ id="dragoon"; n="Dragoon"; base="lancer"; d="The Lancer who fights from the air: longer reach, higher leaps, harder landings."; gate=(M reach 8 spearP 8); small=@((M spearP 6),(M reach 4),(M knockP 8))
    a=@("Dragoon Drills",(M skill_lunge 2 skill_leap 2)); b=@("Sky Piercer",(M finisherUp 4 finisherP 25 jumpP 30)); c=@("Overextend",(M reach 25 spearP 20 def -15)); k=@("Dragoon",(M reach 30 spearP 30 armorPenP 25 powerP 30 aspd -10)) }
 @{ id="grandmaster"; n="Grandmaster"; base="monk"; d="The Monk at the end of the road: fists that need no weapon and a body that needs no armor."; gate=(M unarmedP 10 evade 2); small=@((M unarmedP 6),(M aspd 3),(M evade 1.5))
    a=@("Thousand Forms",(M skill_palmstrike 2 skill_cyclonekick 1 skill_chiwave 1)); b=@("Diamond Body",(M tenacity 25 regenHp 3 res_poison 15 res_fire 10)); c=@("Vow of Poverty",(M unarmedP 30 evade 8 goldP -50)); k=@("Grandmaster",(M unarmedP 50 aspd 15 critD 30 finisherStun 0.6 def -20)) }
 @{ id="sharpshooter"; n="Sharpshooter"; base="rogue"; d="The Ranger who never misses: arrows that pass through everything in line."; gate=(M rangedP 8 crit 2); small=@((M rangedP 6),(M crit 1.5),(M critD 6))
    a=@("Marksman's Drills",(M skill_volley 2 skill_rain 2)); b=@("Killing Wind",(M armorPenP 20 bowP 15 aspd 6)); c=@("Deadeye",(M critD 60 rangedP 15 move -10)); k=@("Sharpshooter",(M pierce 1 rangedP 30 crit 10 critD 30 hpP -10)) }
 @{ id="pathfinder"; n="Pathfinder"; base="wayfarer"; d="The Wayfarer who has walked every road: nothing slows you and everything teaches you."; gate=(M move 3 st 20); small=@((M move 2),(M st 12),(M xpP 3))
    a=@("Fleet Techniques",(M school_movement 1 cdr 4)); b=@("Mountain Goat",(M jumpP 40 climbP 40 swimP 40 breathP 60)); c=@("Travel Light",(M move 10 evade 6 hpP -10)); k=@("Pathfinder",(M move 15 xpP 20 rideP 30 st 60 evade 8 def -15)) }
 @{ id="shadowblade"; n="Shadowblade"; base="assassin"; d="The Assassin become a shadow: killing crits, and a shade's shape to walk unseen."; gate=(M crit 3 daggerP 8); small=@((M critD 7),(M daggerP 6),(M poisonP 6))
    a=@("Assassin's Arts",(M skill_shadowstep 2 skill_poisonblade 1 skill_fan 1)); b=@("Living Shadow",(M form_shade 1 evade 8 stealthP 40 sneakP 30)); c=@("Bleed Them Dry",(M poisonChance 20 bleedChance 20 statusP 30 hpP -10)); k=@("Shadowblade",(M critD 75 crit 8 armorPenP 20 leech 2 def -25 hpP -10)) }
 @{ id="fatespinner"; n="Fatespinner"; base="fortune"; d="The Fortune Seeker who bends luck itself: richer drops, luckier strikes, thinner armor."; gate=(M luck 3 goldP 10); small=@((M luck 1.5),(M goldP 6),(M crit 1.5))
    a=@("Tricks of the Trade",(M school_trap 1 school_projectile 1)); b=@("Midas Touch",(M goldP 40 luck 8)); c=@("Double or Nothing",(M critD 60 crit 5 hpP -15)); k=@("Fatespinner",(M luck 20 xpP 15 crit 10 evade 8 def -20 mr -20)) }
 @{ id="doomcaller"; n="Doomcaller"; base="warlock"; d="The Warlock whose curses do not end: every affliction burns longer and deeper."; gate=(M statusP 8 shadowP 6); small=@((M statusP 6),(M shadowP 6),(M fireP 6))
    a=@("Blackest Arts",(M skill_hex 2 skill_shadowbolt 1 skill_drain 1)); b=@("Hellfire",(M burnChance 15 burnP 30 fireP 15)); c=@("Soul Bargain",(M spellP 25 mcost -15 hpP -15)); k=@("Doomcaller",(M statusP 60 shadowP 25 fireP 25 weakenChance 15 healIn -30)) }
 @{ id="lichlord"; n="Lich Lord"; base="necromancer"; d="The Necromancer past death: you drain the living, wear a wraith's shape, and healing barely reaches you."; gate=(M shadowP 8 leech 1); small=@((M shadowP 6),(M mp 15),(M leech 0.5))
    a=@("Rites of Undeath",(M skill_shadowbolt 2 skill_drain 2)); b=@("Shroud of the Grave",(M form_wraith 1 res_shadow 20 mr 10)); c=@("Phylactery",(M undying 1 hpP -20)); k=@("Lich Lord",(M shadowP 40 leech 4 mleech 2 magicPenP 20 healIn -40 res_holy -30)) }
 @{ id="timelord"; n="Timelord"; base="chronomancer"; d="The Chronomancer who owns the clock: everything of yours is ready sooner."; gate=(M cdr 3 castSpd 5); small=@((M cdr 1.5),(M castSpd 4),(M mp 15))
    a=@("Mastery of Hours",(M skill_chronobolt 2 skill_stasis 1 skill_temporalrift 1)); b=@("Time Dilation",(M move 8 aspd 8 evade 5)); c=@("Borrowed Tomorrow",(M cdr 10 mcost 20)); k=@("Timelord",(M cdr 15 castSpd 25 statusP 30 freezeChance 6 hpP -12)) }
 @{ id="archmage"; n="Archmage"; base="mage"; d="The Mage at full power: stronger spells, wider spells, and nothing between you and a blade."; gate=(M spellP 8 mp 20); small=@((M spellP 6),(M mp 15),(M regenMp 0.6))
    a=@("Arch-Spells",(M skill_fire 2 skill_nova 1 skill_zap 1)); b=@("Spell Weaving",(M castSpd 15 cdr 8 aoeP 15)); c=@("Overchannel",(M spellP 30 mcost 25)); k=@("Archmage",(M spellP 40 magicPenP 25 mpP 25 aoeP 20 def -20 hpP -10)) }
 @{ id="sovereign"; n="Elemental Sovereign"; base="elementalist"; d="The Elementalist who rules every stance: fire, frost, storm and earth as one, and little use for steel."; gate=(M fireP 6 frostP 6 lightningP 6); small=@((M fireP 5),(M frostP 5),(M lightningP 5))
    a=@("Elemental Schools",(M school_fire 1 school_frost 1 school_lightning 1 skill_elementalshift 1)); b=@("Conflux",(M burnChance 12 chillChance 12 shockChance 12 statusP 20)); c=@("Unstable Core",(M aoeP 30 skillP 15 mcost 20)); k=@("Elemental Sovereign",(M fireP 35 frostP 35 lightningP 35 magicPenP 20 chain 1 physicalP -40 res_shadow -20)) }
 @{ id="stormcaller"; n="Stormcaller"; base="shaman"; d="The Shaman the sky answers: lightning that leaps and leaps again, and a spirit of stone to wear."; gate=(M lightningP 8 healP 6); small=@((M lightningP 6),(M healP 5),(M mp 15))
    a=@("Voice of the Storm",(M skill_stormtotem 2 skill_lavaburst 1 skill_healingspring 1)); b=@("Stone Spirit",(M form_golem 1 def 12 res_lightning 15)); c=@("Lightning Rod",(M lightningP 30 shockChance 20 res_lightning -30)); k=@("Stormcaller",(M lightningP 40 chain 3 shockChance 15 aoeP 20 mcost 20)) }
 @{ id="archdruid"; n="Archdruid"; base="druid"; d="The Druid as the wild itself: deeper regrowth, stronger forms, and wings. Fire is your enemy."; gate=(M poisonP 8 regenHp 1); small=@((M poisonP 6),(M regenHp 0.8),(M thorns 3))
    a=@("Old Growth",(M skill_thornvolley 2 skill_entangle 2)); b=@("Sky Shape",(M form_drake 1 formDurP 25 jumpP 20)); c=@("Bark Skin",(M def 30 thorns 25 move -8 aspd -5)); k=@("Archdruid",(M formP 30 regenHp 5 healP 30 poisonP 30 rootChance 10 fireP -30 res_fire -25)) }
 @{ id="beastlord"; n="Beast Lord"; base="shapeshifter"; d="The Shapeshifter who would rather not change back: forms that last, hit hard and return fast."; gate=(M formP 8 formDurP 10); small=@((M formP 6),(M formDurP 8),(M hp 20))
    a=@("Many Skins",(M form_fox 1 formCdr 20)); b=@("Apex Predator",(M formP 25 crit 5 leech 1.5)); c=@("Lost to the Wild",(M formP 30 formDurP 50 spellP -25 mpP -15)); k=@("Beast Lord",(M formP 50 formDurP 100 formCdr 30 hpP 10 skillP -30)) }
 @{ id="maestro"; n="Maestro"; base="bard"; d="The Bard at the height of the art: every song faster, wider and stronger."; gate=(M castSpd 5 healP 6); small=@((M castSpd 4),(M healP 5),(M allP 2))
    a=@("Master Works",(M skill_sonicriff 2 skill_balladheroes 1 skill_mendingverse 1)); b=@("Standing Ovation",(M allP 8 aoeP 20 goldP 20)); c=@("Encore",(M cdr 12 mcost 20)); k=@("Maestro",(M allP 12 castSpd 25 healP 30 aoeP 25 hpP -15)) }
 @{ id="highpriest"; n="High Priest"; base="cleric"; d="The Cleric as the voice of the light: the strongest healing there is, and no hand for weapons."; gate=(M healP 10 holyP 6); small=@((M healP 6),(M holyP 6),(M mp 15))
    a=@("Greater Miracles",(M skill_heal 2 skill_smite 1 skill_consecrate 1)); b=@("Halo",(M regenHp 3 res_shadow 20 mr 12 healIn 15)); c=@("Martyr",(M healP 40 hpP -15)); k=@("High Priest",(M healP 60 holyP 30 mpP 20 judgedChance 15 meleeP -30 rangedP -30)) }
 @{ id="crusader"; n="Crusader"; base="paladin"; d="The Paladin on the march: judgement on every blow, behind a wall of faith."; gate=(M holyP 8 def 6); small=@((M holyP 6),(M def 5),(M maceP 8))
    a=@("Holy Orders",(M skill_smite 2 skill_consecrate 1 skill_shieldbash 1)); b=@("Bulwark of Faith",(M block 15 mr 15 hpP 8)); c=@("Zeal",(M holyP 25 aspd 10 mcost 20)); k=@("Crusader",(M holyP 40 maceP 30 judgedChance 20 finisherStun 0.5 thorns 20 move -8)) }
 @{ id="runelord"; n="Runelord"; base="spellblade"; d="The Spellblade whose sword is a spell: Magic pours into every swing."; gate=(M magToDmg 0.2 spellP 5); small=@((M magToDmg 0.1),(M spellP 4),(M meleeP 4))
    a=@("Rune Mastery",(M skill_arcanestrike 2 skill_zap 1 skill_cleave 1)); b=@("Storm Blade",(M lightningP 20 shockChance 12 chain 1)); c=@("Arcane Overload",(M magToDmg 0.6 mcost 25)); k=@("Runelord",(M magToDmg 1 spellP 20 meleeP 20 mleech 2 hpP -12 def -15)) }
 # ---- 2026-12-06: the nine new classes
 @{ id="nosferatu"; n="Nosferatu"; base="vampire"; d="The Vampire as an old lord of the night: every wound a feast, and the sun your enemy."; gate=(M leech 1 shadowP 6); small=@((M leech 0.5),(M shadowP 6),(M evade 1.5))
    a=@("Bloodline Arts",(M skill_bloodlash 2 skill_batswarm 1 skill_sanguineburst 1)); b=@("Lord of Bats",(M cls_formDur 30 evade 8 move 6)); c=@("Undying Thirst",(M leech 3 cls_resGain 30 healIn -30)); k=@("Nosferatu",(M leech 5 cls_resP 50 shadowP 35 critD 30 res_holy -30 res_fire -15)) }
 @{ id="lycan"; n="Lycan Lord"; base="werewolf"; d="The Werewolf who rules the pack: a longer moon, a bigger pack and a hunger that never ends."; gate=(M clawsP 8 hp 20); small=@((M clawsP 6),(M meleeP 5),(M hp 15))
    a=@("Hunter's Instinct",(M skill_rendingclaws 2 skill_pounce 1 skill_savagebite 1)); b=@("Pack Lord",(M cls_minionCap 1 cls_minionP 30 skill_packcall 1)); c=@("Lost to the Moon",(M cls_formP 30 cls_formDur 40 spellP -30 mr -10)); k=@("Lycan Lord",(M cls_resP 50 meleeP 25 hpP 15 leech 2 bleedChance 15 res_holy -15)) }
 @{ id="shadowmaster"; n="Kage"; base="ninja"; d="The Ninja who leads the hidden village: a jutsu for everything and a shadow for every foe."; gate=(M crit 3 evade 2); small=@((M critD 6),(M daggerP 6),(M evade 1.5))
    a=@("Forbidden Scrolls",(M skill_dragonflame 2 skill_shadowclone 1 skill_shuriken 1)); b=@("Shadow Village",(M cls_minionCap 1 cls_minionP 30 stealthP 40)); c=@("Final Gate",(M critD 50 cls_resGain 40 hpP -15)); k=@("Kage",(M crit 10 critD 60 cls_resMax 50 evade 10 move 8 def -20 hpP -10)) }
 @{ id="mechlord"; n="Arch-Engineer"; base="technomancer"; d="The Technomancer whose workshop marches with him: bigger guns, more drones, a mech that never sleeps."; gate=(M lightningP 6 def 6); small=@((M lightningP 6),(M spellP 4),(M def 5))
    a=@("Blueprints",(M skill_gatlingturret 2 skill_attackdrones 1 skill_rocketbarrage 1)); b=@("Titan Frame",(M cls_formDur 50 cls_formP 25 def 15)); c=@("Redline",(M cls_resP 50 cls_resGain 30 res_fire -25)); k=@("Arch-Engineer",(M cls_minionCap 2 cls_minionP 30 spellP 25 lightningP 25 move -8)) }
 @{ id="archsummoner"; n="Grand Summoner"; base="summoner"; d="The Summoner with an army: more minions, stronger bindings, and a body that does nothing itself."; gate=(M cls_minionP 10 spellP 5); small=@((M cls_minionP 6),(M spellP 4),(M mp 15))
    a=@("Greater Bindings",(M skill_summongolem 2 skill_summonimp 1 skill_spiritwolves 1)); b=@("Phoenix Pact",(M skill_callphoenix 2 fireP 20 res_fire 15)); c=@("Hollow Vessel",(M cls_minionP 40 hpP -15 def -10)); k=@("Grand Summoner",(M cls_minionCap 3 cls_minionP 40 spellP -20 meleeP -30)) }
 @{ id="undisputed"; n="Undisputed"; base="boxer"; d="The Boxer with every belt: faster hands, a harder chin and a finisher nobody gets up from."; gate=(M unarmedP 10 aspd 3); small=@((M unarmedP 6),(M aspd 3),(M evade 1.5))
    a=@("Championship Rounds",(M skill_onetwo 2 skill_haymaker 1 skill_hundredfists 1)); b=@("Iron Chin",(M tenacity 30 hpP 12 thorns 15)); c=@("All In",(M cls_resP 50 powerP 30 def -20)); k=@("Undisputed",(M unarmedP 50 aspd 15 cls_resGain 40 finisherStun 0.6 move 8 block -25)) }
 @{ id="archangel"; n="Archangel"; base="angel"; d="The Angel at the head of the host: judgement from on high, and wings that never tire."; gate=(M holyP 8 healP 6); small=@((M holyP 6),(M healP 5),(M jumpP 6))
    a=@("Choir of Heaven",(M skill_judgement 2 skill_lightjavelin 1 skill_seraphmend 1)); b=@("Sixfold Wings",(M cls_formDur 50 jumpP 40 move 8)); c=@("Martyr's Light",(M holyP 30 cls_resGain 30 hpP -15)); k=@("Archangel",(M holyP 40 healP 30 cls_formP 30 judgedChance 15 res_shadow 20 res_fire -15)) }
 @{ id="archfiend"; n="Archdemon"; base="demon"; d="The Demon who rules a circle of hell: every price paid in blood buys twice as much."; gate=(M fireP 8 leech 1); small=@((M fireP 6),(M shadowP 6),(M leech 0.5))
    a=@("Infernal Rites",(M skill_hellfireslash 2 skill_hellfireorb 1 skill_abyssaleruption 1)); b=@("Wings of the Pit",(M cls_formDur 40 cls_formP 25 res_fire 20)); c=@("Blood Price",(M cls_resGain 40 allP 15 healIn -30)); k=@("Archdemon",(M fireP 40 shadowP 40 cls_resP 50 leech 3 res_holy -40)) }
 @{ id="ironclad"; n="Ironclad"; base="warden"; d="The Warden as a walking wall: nothing gets through, and nothing hurries you."; gate=(M hp 30 def 8); small=@((M hp 20),(M axeP 7),(M bleedP 8))
    a=@("Line Holder",(M skill_warcry 2 skill_shieldbash 1 skill_taunt 1)); b=@("Rend",(M bleedChance 20 bleedP 30 armorPenP 15)); c=@("Rooted",(M def 30 tenacity 25 move -10)); k=@("Ironclad",(M def 45 hpP 20 thorns 30 res_fire 15 res_frost 15 res_lightning 15 aspd -12 move -8)) }
)
$nodes = New-Object System.Collections.ArrayList; $adj = @{}
$paths = [ordered]@{}
foreach ($ap in $Adv) {
  $i = [array]::IndexOf($classes, $ap.base); if ($i -lt 0) { throw "advanced path $($ap.id): no base wedge $($ap.base)" }
  $a = -90 + $i * $d; $col = $Theme[$ap.base].col; $si = 0
  $p = P (700 * $RA) $a; $g = Add-Node $p[0] $p[1] "gate" $ap.n $ap.gate $col $ap.id $ap.d
  $paths[$ap.id] = [ordered]@{ n = $ap.n; base = $ap.base; baseName = $names[$ap.base]; root = $g; d = $ap.d; col = $col }
  $prev = $g; $sp = @()
  foreach ($r in 850, 1000, 1150, 1300, 1450, 1600) { $m = $ap.small[$si++ % 3]; $p = P ($r * $RA) $a; $x = Add-Node $p[0] $p[1] "small" (SmallName $m) $m $col $ap.id; Link $prev $x; $prev = $x; $sp += $x }
  $p = P (1780 * $RA) $a; $ks = Add-Node $p[0] $p[1] "key" $ap.k[0] $ap.k[1] $col $ap.id; Link $prev $ks
  # skills notable off the second small; passive behind a small off the third; pact behind a small off the fifth
  $p = P (1040 * $RA) ($a - $d * 0.33); $x = Add-Node $p[0] $p[1] "notable" $ap.a[0] $ap.a[1] $col $ap.id; Link $sp[1] $x
  $m = $ap.small[$si++ % 3]; $p = P (1200 * $RA) ($a + $d * 0.28); $s1 = Add-Node $p[0] $p[1] "small" (SmallName $m) $m $col $ap.id; Link $sp[2] $s1
  $p = P (1330 * $RA) ($a + $d * 0.36); $x = Add-Node $p[0] $p[1] "notable" $ap.b[0] $ap.b[1] $col $ap.id; Link $s1 $x
  $m = $ap.small[$si++ % 3]; $p = P (1500 * $RA) ($a - $d * 0.24); $s2 = Add-Node $p[0] $p[1] "small" (SmallName $m) $m $col $ap.id; Link $sp[4] $s2
  $p = P (1640 * $RA) ($a - $d * 0.3); $x = Add-Node $p[0] $p[1] "notable" $ap.c[0] $ap.c[1] $col $ap.id "A pact: power with a price."; Link $s2 $x
}
foreach ($c in $classes) { if (-not ($Adv | Where-Object { $_.base -eq $c })) { throw "no advanced path for $c" } }
foreach ($nd in $nodes) { $nd.adj = @($adj[$nd.id] | Sort-Object) }
$out = [ordered]@{ _help = "Generated by tools/gen_tree.ps1 (edit that, then run it). The ADVANCED tree (A-15): a second layer of the skill tree window. unlock.points = points a hero must have invested in the base tree before any advanced node can be taken; a path's gate also needs its base path's keystone OR unlock.armNodes nodes of that base path. Advanced nodes cost the same skill tree points (data/progression.json levelUp.tree per level). paths: advanced id -> name, base path (arm in data/skilltree.json), root = its gate node (ids here are local; the game adds the base tree's node count). Node types: gate, small, notable, key (capstone)."
  version = $version; unlock = [ordered]@{ points = 40; armNodes = 8 }; rings = @((700 * $RA), (1780 * $RA)); paths = $paths; nodes = $nodes }
$json = $out | ConvertTo-Json -Depth 6 -Compress
[IO.File]::WriteAllText((Join-Path $root "data\skilltree_adv.json"), $json, (New-Object Text.UTF8Encoding $false))
"advanced nodes: $($nodes.Count), paths: $($paths.Count)"
