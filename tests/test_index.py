"""Run this test after a Release build."""

import json
import math
from pathlib import Path
import struct
import subprocess
import tempfile
import unittest


class BitWriter:
    def __init__(self):
        self.bits = []

    def u(self, value, width):
        for n in range(width):
            self.bits.append((value >> n) & 1)

    def flag(self, v):
        self.bits.append(1 if v else 0)

    def f32(self, value):
        raw = struct.unpack("<I", struct.pack("<f", value))[0]
        self.u(raw, 32)

    def string(self, text):
        data = text.encode("latin-1")
        self.flag(False)
        self.u(len(data), 8)
        for b in data:
            self.u(b, 8)

    def to_bytes(self):
        out = bytearray((len(self.bits) + 7) // 8)
        for i, bit in enumerate(self.bits):
            out[i // 8] |= bit << (i % 8)
        return bytes(out)


def message_packet(arguments):
    w = BitWriter()
    w.u(0, 2)  # no rate updates
    w.flag(True)  # has events
    w.flag(True)  # event present
    w.flag(False)  # not guaranteed
    w.u(1032 - 1024, 7)  # RemoteCall
    w.u(len(arguments), 5)
    for argument in arguments:
        w.string(argument)
    w.flag(False)  # end events
    w.flag(False)  # no control
    w.flag(False)  # no ghosts
    return w.to_bytes()


def write_sensed(w, *changes):
    # the play screen's control section, without a control object, and changes to whom the team's sensors see
    w.flag(True); w.u(1, 3); w.flag(False); w.u(1, 32); w.flag(True); w.u(0, 8); w.u(1023, 10)
    w.flag(False); w.flag(False); w.flag(False)  # inventory, two more numbers
    for word, bits in changes: w.flag(True); w.u(word, 3); w.u(bits, 32)
    w.flag(False)


def write_flag_image(w, image_type, initial):
    # images block with only image 2 (the flag slot) sent; Type is written as type + 1
    w.flag(True)
    for i in range(8):
        w.flag(i == 2)
        if i == 2:
            w.u(image_type + 1, 8); w.flag(False); w.flag(False); w.flag(False); w.u(0, 3)  # type, team, trigger, ammo, fire
            if initial:
                w.flag(False)  # firing


def scene_and_wire_packets(flag_images=None):
    # flag_images: (first, second) image 2 type for the Player ghost in each packet, -1 for none
    packets = []

    # Packet 1: PlayerAdd (1099), SimMessage (1025), SelectCommander (1110),
    # DataBlock marker for group 3 (Armor) with count=1 (index=255), plus Explosion (535) & Player (536) ghosts.
    w = BitWriter()
    w.u(0, 2)  # no rate updates
    w.flag(True)  # has events

    # Event 1: PlayerAdd (1099)
    w.flag(True); w.flag(False); w.u(1099 - 1024, 7)
    w.u(2048, 32)  # client id 2048 (slot 0)
    w.flag(False)  # ai
    w.string("Ada")
    w.string("base")
    w.string("female1")
    w.u(0, 1)      # gender
    w.u(0, 32)     # commander
    w.flag(True); w.u(0, 3)  # team 0

    # Event 2: SimMessage (1025)
    w.flag(True); w.flag(False); w.u(1025 - 1024, 7)
    w.flag(True); w.u(1, 10)  # ghost target
    w.flag(True); w.u(1, 1)   # 1-bit value

    # Event 3: SelectCommander (1110)
    w.flag(True); w.flag(False); w.u(1110 - 1024, 7)
    w.u(0, 7)       # slot 0
    w.flag(False)   # no commander

    # Event 4: DataBlock marker (1112) group 3 (Armor), size=1, block=255
    w.flag(True); w.flag(False); w.u(1112 - 1024, 7)
    w.u(3, 6); w.u(1, 8); w.u(255, 8)

    # Event 5: PlayerSay (1107) with embedded ~w sound cue
    w.flag(True); w.flag(False); w.u(1107 - 1024, 7)
    w.u(2048, 12); w.u(2, 5); w.string("Shazbot!~wdsgst1")

    w.flag(False)  # end events
    w.flag(False)  # no control

    # Ghosts section
    w.flag(True)   # has ghosts
    w.flag(False)  # ghostAlways = false
    w.u(0, 3)      # idBits = 3 (0..7)

    # Ghost 1: Explosion (535)
    w.flag(True); w.u(1, 3); w.flag(False)
    w.u(535, 10)
    w.flag(False)  # GameBase base=false

    # Ghost 2: Player (536) initial create
    w.flag(True); w.u(2, 3); w.flag(False)
    w.u(536, 10)
    # ShapeBase -> GameBase
    w.flag(True); w.u(0, 4)          # team 0
    w.flag(True); w.u(0, 7)          # ctrlClient slot 0
    w.flag(True); w.u(0, 7)          # ownerClient slot 0
    w.flag(False); w.flag(False); w.flag(False)  # shield, threads, fade
    w.flag(True); w.u(0, 2); w.flag(False)       # dat (group 3 size 1 -> 2 bits), ai=false
    w.flag(False)  # mountMask
    w.flag(False)  # life
    # move
    w.flag(True)
    w.u(16, 5)     # pitch ~0
    w.f32(10.0); w.f32(20.0); w.f32(5.0)  # pos
    w.flag(False)  # vel=false
    w.flag(True)   # contact
    w.u(0, 9)      # rotZ=0
    # initial=true -> no Move/energy/noInterp
    w.flag(False)  # anim
    w.flag(False)  # recharge
    w.flag(False); w.flag(False)  # pda, crouch
    if flag_images:
        write_flag_image(w, flag_images[0], True)
    else:
        w.flag(False)  # images

    w.flag(False)  # end ghosts
    packets.append((100, w.to_bytes()))

    # Packet 2: PSC control for Player ghost 2 + Ghost 2 move update (jetting=True)
    w2 = BitWriter()
    w2.u(0, 2)     # no rate updates
    w2.flag(False) # no events
    w2.flag(True)  # has control (PSC)
    w2.u(0, 3)     # guiMode=0
    w2.flag(False) # scoresVisible
    w2.u(1, 32)    # lastMoveAck
    w2.flag(True)  # has control ghost
    w2.u(0, 8)     # damageFlash
    w2.u(2, 10)    # controlGhost = 2 (Player)
    # PlayerControl
    w2.u(0, 2)     # ping
    w2.f32(0.5)    # yaw
    w2.flag(True)  # has pos
    w2.f32(15.0); w2.f32(30.0); w2.f32(12.0)  # pos
    w2.f32(5.0); w2.f32(10.0); w2.f32(7.0)    # vel
    w2.f32(0.1)    # pitch
    w2.f32(80.0)   # energy
    w2.flag(False) # contact
    w2.flag(True)  # jet
    w2.u(64, 7)    # traction
    w2.flag(False) # crouch
    w2.u(0, 4)     # jumpAge
    # Inventory clear & delta
    w2.flag(False) # clear
    w2.flag(False) # delta

    # Ghosts update for ghost 2 (Player)
    w2.flag(True); w2.flag(False); w2.u(0, 3)
    w2.flag(True); w2.u(2, 3); w2.flag(False)
    w2.flag(False); w2.flag(False); w2.flag(False); w2.flag(False)  # base, shield, threads, fade
    w2.flag(False)  # dat
    w2.flag(False)  # mount
    w2.flag(False)  # life
    w2.flag(True)   # move
    w2.u(18, 5)     # pitch
    w2.f32(15.0); w2.f32(30.0); w2.f32(12.0)
    w2.flag(False)  # vel
    w2.flag(False)  # contact
    w2.u(64, 9)     # rotZ
    # non-initial move block: fwd, back, left, right, jet, jump, crouch, energy, skip, noInterp
    w2.u(15, 4); w2.u(0, 4); w2.u(0, 4); w2.u(0, 4)
    w2.flag(True); w2.flag(False); w2.flag(False)  # jet=True
    w2.u(100, 7); w2.u(0, 4); w2.flag(False)
    w2.flag(False); w2.flag(False); w2.flag(False); w2.flag(False)  # anim, recharge, pda, crouch
    if flag_images:
        write_flag_image(w2, flag_images[1], False)
    else:
        w2.flag(False)  # images
    w2.flag(False)  # end ghosts
    packets.append((2500, w2.to_bytes()))

    return packets


def run_index(recording_bytes, mode="--index"):
    project = Path(__file__).resolve().parents[1]
    with tempfile.TemporaryDirectory() as folder:
        rec = Path(folder) / "test.rec"
        rec.write_bytes(recording_bytes)
        return json.loads(subprocess.check_output(
            ["dotnet", str(project / "bin/Release/net8.0/T1DemoStudio.dll"), mode, str(rec)]))


class IndexTest(unittest.TestCase):
    def test_server_reports(self):
        recording = bytearray(8)
        reports = [("MidAirDisc", "Ada", "Bea", "1.2"), ("MidAirNade", "Bea", "Ada"),
                   ("KillUpdate", "Bea", "Ada", "Disc"), ("FlagCaptured", "0", "Ada")]
        for index, args in enumerate(reports, 1):
            packet = message_packet(args)
            recording.extend(struct.pack("<IBH", 100 * index, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))
        result = run_index(recording)
        self.assertEqual(result["Decoded"], 4)
        self.assertIsNone(result["Warning"])
        self.assertEqual([m["Kind"] for m in result["Marks"]], ["Midair", "Midair", "Kill", "Capture"])
        self.assertEqual([m["Ms"] for m in result["Marks"]], [100, 200, 300, 400])
        self.assertIn("Ada → Bea", result["Marks"][2]["Text"])
        self.assertEqual([m.get("Who") for m in result["Marks"]], [["Ada", "Bea"], ["Bea", "Ada"], ["Ada", "Bea"], None])

    def test_team_deathmatch_three_teams(self):
        # dm.cs team play: the 1.11 scoreboard counts and the score line the server echoes every 40 s
        w = BitWriter()
        w.u(0, 2); w.flag(True)
        for team, name in enumerate(["Red", "Blue", "Green"]):  # TeamAdd (1103)
            w.flag(True); w.flag(False); w.u(1103 - 1024, 7); w.u(0, 32); w.u(team, 32); w.string(name); w.string("base")
        for slot, (name, team) in enumerate([("Ada", 0), ("Bea", 1), ("Cy", 2), ("Dee", 0)]):  # PlayerAdd (1099)
            w.flag(True); w.flag(False); w.u(1099 - 1024, 7); w.u(2048 + slot, 32); w.flag(False)
            w.string(name); w.string("base"); w.string("female1"); w.u(0, 1); w.u(0, 32); w.flag(True); w.u(team, 3)
        w.flag(False); w.flag(False); w.flag(False)
        roster = w.to_bytes()
        calls = [("cp", "<jc>Mission: Rumble  Mission Type: DM", "5")]
        lines = ["Ada blasts Bea with a well-placed disc."] * 3 + ["Ada blasts Cy with a well-placed disc.",
                 "Bea blasts Cy with a well-placed disc.", "Ada mows down her teammate, Dee", "Cy dies.", "Cy ends it all.",
                 "Red: -5, Blue: -1, Green: 0"]
        recording = bytearray(8)
        recording.extend(struct.pack("<IBH", 100, 255, len(roster)) + roster)
        packets = [message_packet(c) for c in calls]
        for text in lines:
            s = BitWriter()
            s.u(0, 2); s.flag(True)
            s.flag(True); s.flag(False); s.u(1107 - 1024, 7); s.u(0, 12); s.u(0, 5); s.string(text)
            s.flag(False); s.flag(False); s.flag(False)
            packets.append(s.to_bytes())
        for index, packet in enumerate(packets, 2):
            recording.extend(struct.pack("<IBH", 100 * index, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))
        info = run_index(recording)["Info"]
        match = info["Matches"][0]
        self.assertEqual(match["Type"], "DM")
        self.assertEqual(match["Scores"], {"0": -5, "1": -1, "2": 0})
        p = {s["Name"]: s for s in match["Players"]}
        # Ada: 4 kills, her team kill is her one board death: efficiency floor(100 * 4 / 5), score 4 - 1
        self.assertEqual((p["Ada"]["Kills"], p["Ada"]["BoardDeaths"], p["Ada"]["Efficiency"], p["Ada"]["Score"]), (4, 1, 80, 3))
        # Cy: killed twice, died once with no killer and once by suicide; only the suicide costs score
        self.assertEqual((p["Cy"]["BoardDeaths"], p["Cy"]["Efficiency"], p["Cy"]["Score"]), (4, 0, -1))
        self.assertEqual(p["Dee"]["BoardDeaths"], 0)  # being team-killed is no death on the board
        self.assertIn("<td>Efficiency</td>", info["StatsHtml"])
        self.assertIn("Red -5 &#183; Blue -1 &#183; Green 0 (score)", info["StatsHtml"])

    def test_free_for_all_best_players(self):
        # dm.cs with one team is free-for-all: "The Best Player(s)" is the top efficiency, ties included
        w = BitWriter()
        w.u(0, 2); w.flag(True)
        w.flag(True); w.flag(False); w.u(1103 - 1024, 7); w.u(0, 32); w.u(0, 32); w.string("Deathmatch"); w.string("base")
        for slot, name in enumerate(["Ada", "Bea", "Cy"]):
            w.flag(True); w.flag(False); w.u(1099 - 1024, 7); w.u(2048 + slot, 32); w.flag(False)
            w.string(name); w.string("base"); w.string("female1"); w.u(0, 1); w.u(0, 32); w.flag(True); w.u(0, 3)
        w.flag(False); w.flag(False); w.flag(False)
        roster = w.to_bytes()
        lines = (["Ada blasts Cy with a well-placed disc."] * 5 + ["Bea blasts Cy with a well-placed disc."] * 5
                 + ["Cy blasts Ada with a well-placed disc.", "Cy blasts Bea with a well-placed disc."])
        recording = bytearray(8)
        recording.extend(struct.pack("<IBH", 100, 255, len(roster)) + roster)
        packets = [message_packet(("cp", "<jc>Mission: Brawl  Mission Type: DM", "5"))]
        for text in lines:
            s = BitWriter()
            s.u(0, 2); s.flag(True)
            s.flag(True); s.flag(False); s.u(1107 - 1024, 7); s.u(0, 12); s.u(0, 5); s.string(text)
            s.flag(False); s.flag(False); s.flag(False)
            packets.append(s.to_bytes())
        for index, packet in enumerate(packets, 2):
            recording.extend(struct.pack("<IBH", 100 * index, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))
        info = run_index(recording)["Info"]
        p = {s["Name"]: s for s in info["Matches"][0]["Players"]}
        self.assertEqual([p[n]["Efficiency"] for n in ("Ada", "Bea", "Cy")], [83, 83, 16])  # floor(100 * 5 / 6), floor(100 * 2 / 12)
        self.assertIn("Ada, Bea with an efficiency of 83%", info["StatsHtml"])
        self.assertNotIn("Totals", info["StatsHtml"])

    def test_find_retrieve_and_destroy_objectives(self):
        # flag-original.cs and staticshapes.cs wording, as server messages (PlayerSay from 0, type 0)
        lines = ["Macros took the East Flag.~wflag1.wav", "Macros dropped the East Flag!", "Bea took the East Flag.~wflag1.wav",
                 "Bea conveyed the East Flag to base.", "Ada destroyed an objective!", "You took Friendly Fire from Bea!"]
        recording = bytearray(8)
        for index, text in enumerate(lines, 1):
            w = BitWriter()
            w.u(0, 2); w.flag(True)
            w.flag(True); w.flag(False); w.u(1107 - 1024, 7); w.u(0, 12); w.u(0, 5); w.string(text)
            w.flag(False); w.flag(False); w.flag(False)
            packet = w.to_bytes()
            recording.extend(struct.pack("<IBH", 100 * index, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))
        result = run_index(recording)
        self.assertEqual([m["Text"] for m in result["Marks"] if m["Kind"] == "Capture"], [lines[3], lines[4]])
        players = {p["Name"]: p for p in result["Info"]["Matches"][0]["Players"]}
        self.assertEqual((players["Macros"]["Grabs"], players["Macros"]["Drops"]), (1, 1))
        self.assertEqual((players["Bea"]["Pickups"], players["Bea"]["Caps"]), (1, 1))

    def test_team_score_heading_is_no_team(self):
        # setTeamScoreHeading arrives as DeltaScore for team -1; an unknown capper's team is still the flag's opponent
        w = BitWriter()
        w.u(0, 2); w.flag(True)
        for team, name in enumerate(["Red", "Blue"]):
            w.flag(True); w.flag(False); w.u(1103 - 1024, 7); w.u(0, 32); w.u(team, 32); w.string(name); w.string("base")
        w.flag(True); w.flag(False); w.u(1101 - 1024, 7); w.flag(True); w.u(0, 4); w.u(0, 32); w.string("Team Name\tScore")
        w.flag(False); w.flag(False); w.flag(False)
        roster = w.to_bytes()
        s = BitWriter()
        s.u(0, 2); s.flag(True)
        s.flag(True); s.flag(False); s.u(1107 - 1024, 7); s.u(0, 12); s.u(0, 5); s.string("Stranger captured the Red flag!")
        s.flag(False); s.flag(False); s.flag(False)
        cap = s.to_bytes()
        recording = bytearray(8)
        for index, packet in enumerate([roster, cap], 1):
            recording.extend(struct.pack("<IBH", 100 * index, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))
        result = run_index(recording)
        self.assertEqual([m["Team"] for m in result["Marks"] if m["Kind"] == "Capture"], [1])
        self.assertEqual(result["Scene"]["TeamNames"], ["Red", "Blue"])

    def test_team_score_from_heading_column(self):
        # LT servers: Team::setScore's number is a fixed sort key (9, 8); the score is the text's "Score" column
        w = BitWriter()
        w.u(0, 2); w.flag(True)
        for team, name in enumerate(["Red", "Blue"]):
            w.flag(True); w.flag(False); w.u(1103 - 1024, 7); w.u(0, 32); w.u(team, 32); w.string(name); w.string("base")
        w.flag(True); w.flag(False); w.u(1101 - 1024, 7); w.flag(True); w.u(0, 4); w.u(0, 32); w.string("Team Name\t\xc8Score\t\xd6Players")
        for team, (key, text) in enumerate([(9, "%t\t   2\t 5"), (8, "%t\t   1\t 4")]):
            w.flag(True); w.flag(False); w.u(1101 - 1024, 7); w.flag(True); w.u(team + 1, 4); w.u(key, 32); w.string(text)
        w.flag(False); w.flag(False); w.flag(False)
        packet = w.to_bytes()
        recording = bytearray(8) + struct.pack("<IBH", 100, 255, len(packet)) + packet + struct.pack("<I", 0xffffffff)
        scores = {int(t): s for _, t, s in run_index(recording)["Scene"]["TeamScores"]}
        self.assertEqual(scores, {0: 2, 1: 1})

    def test_kill_mark_after_decode_error(self):
        # A KillTrak whose packet then fails to decode is taken back; the next packet's stock message must not
        # replace a mark that is gone
        w = BitWriter()
        w.u(0, 2); w.flag(True)
        for slot, name in enumerate(["Ada", "Bea"]):
            w.flag(True); w.flag(False); w.u(1099 - 1024, 7); w.u(2048 + slot, 32); w.flag(False)
            w.string(name); w.string("base"); w.string("female1"); w.u(0, 1); w.u(0, 32); w.flag(True); w.u(slot, 3)
        w.flag(False); w.flag(False); w.flag(False)
        roster = w.to_bytes()
        k = BitWriter()
        k.u(0, 2); k.flag(True)
        k.flag(True); k.flag(False); k.u(1032 - 1024, 7); k.u(4, 5)
        for argument in ("KillTrak", "2048", "2049", "Disc"):
            k.string(argument)
        k.flag(True); k.flag(False); k.u(127, 7)  # an event class that does not exist: the packet fails here
        bad = k.to_bytes()
        s = BitWriter()
        s.u(0, 2); s.flag(True)
        s.flag(True); s.flag(False); s.u(1107 - 1024, 7); s.u(0, 12); s.u(0, 5); s.string("Ada blasts Bea with a well-placed disc.")
        s.flag(False); s.flag(False); s.flag(False)
        recording = bytearray(8)
        for index, packet in enumerate([roster, bad, s.to_bytes()], 1):
            recording.extend(struct.pack("<IBH", 100 * index, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))
        result = run_index(recording)
        self.assertEqual([m["Text"] for m in result["Marks"] if m["Kind"] == "Kill"], ["Ada blasts Bea with a well-placed disc."])

    def test_find_retrieve_flag_stand_timeout(self):
        # flag-original.cs: the carrier's own "didn't get ... to a flag stand in time" ends the carry; a lowercase
        # "flag" in an objective name is still a Find and Retrieve flag
        lines = ["Ada took the East Flag.~wflag1.wav", "You didn't get the East Flag to a flag stand in time!",
                 "Bea took the west flag.~wflag1.wav", "Bea dropped the west flag!"]
        recording = bytearray(8)
        for index, text in enumerate(lines, 1):
            w = BitWriter()
            w.u(0, 2); w.flag(True)
            w.flag(True); w.flag(False); w.u(1107 - 1024, 7); w.u(0, 12); w.u(0, 5); w.string(text)
            w.flag(False); w.flag(False); w.flag(False)
            packet = w.to_bytes()
            recording.extend(struct.pack("<IBH", 1000 * index, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))
        players = {p["Name"]: p for p in run_index(recording)["Info"]["Matches"][0]["Players"]}
        self.assertEqual(players["Ada"]["FlagMs"], 1000)
        self.assertEqual((players["Bea"]["Grabs"], players["Bea"]["Drops"]), (1, 1))

    def test_trailing_garbage(self):
        # Garbage after the last record and no end marker: kept as damage, the records before it still read
        packet = message_packet(("MidAirDisc", "Ada", "Bea", "1.2"))
        body = bytearray(8) + struct.pack("<IBH", 100, 255, len(packet)) + packet
        stray = b"\x07\x00" + struct.pack("<IBH", 200, 255, 0) + b"\x11\x22\x33"  # a record-like run in the garbage
        for tail in (b"\x00" * 8, b"\xff\xff\xff\xff\x07", b"\x00" * 6, b"\x07\xff\xff\xff\xff",
                     b"\x07\x00\xff\xff\xff\xff", stray):
            result = run_index(bytes(body + tail))
            self.assertEqual((result["Decoded"], result["Packets"]), (1, 1), tail)
            self.assertIn("damaged", result["Warning"].lower())
            self.assertNotIn("cut off", result["Warning"].lower())
        # Damage immediately before a valid final record followed by the 4-byte 0xffffffff end marker
        p2 = message_packet(("MidAirNade", "Bea", "Ada"))
        resynced = run_index(bytes(body + b"\x07\x00" + struct.pack("<IBH", 200, 255, len(p2)) + p2 + struct.pack("<I", 0xffffffff)))
        self.assertEqual((resynced["Decoded"], resynced["Packets"]), (2, 2))
        self.assertIn("damaged", resynced["Warning"].lower())
        self.assertNotIn("cut off", resynced["Warning"].lower())
        self.assertEqual([m["Kind"] for m in resynced["Marks"]], ["Midair", "Midair"])

    def test_mission_reset_clears_team_scores(self):
        # Match 1 gets a server score (3-2); Match 2 starts with MissionReset and sends no DeltaScore.
        # Match 2 must not inherit Match 1's scores.
        w1 = BitWriter()
        w1.u(0, 2); w1.flag(True)
        for team, name in enumerate(["Red", "Blue"]):
            w1.flag(True); w1.flag(False); w1.u(1103 - 1024, 7); w1.u(0, 32); w1.u(team, 32); w1.string(name); w1.string("base")
        w1.flag(True); w1.flag(False); w1.u(1099 - 1024, 7); w1.u(2048, 32); w1.flag(False)
        w1.string("Ada"); w1.string("base"); w1.string("female1"); w1.u(0, 1); w1.u(0, 32); w1.flag(True); w1.u(0, 3)
        w1.flag(True); w1.flag(False); w1.u(1101 - 1024, 7); w1.flag(True); w1.u(0, 4); w1.u(0, 32); w1.string("Team Name\tScore")
        w1.flag(True); w1.flag(False); w1.u(1101 - 1024, 7); w1.flag(True); w1.u(1, 4); w1.u(3, 32); w1.string("%t\t  3")
        w1.flag(True); w1.flag(False); w1.u(1101 - 1024, 7); w1.flag(True); w1.u(2, 4); w1.u(2, 32); w1.string("%t\t  2")
        w1.flag(True); w1.flag(False); w1.u(1107 - 1024, 7); w1.u(0, 12); w1.u(0, 5); w1.string("Ada captured the Blue flag!")
        w1.flag(False); w1.flag(False); w1.flag(False)
        w2 = BitWriter()
        w2.u(0, 2); w2.flag(True)
        w2.flag(True); w2.flag(False); w2.u(1104 - 1024, 7)  # MissionReset
        w2.flag(True); w2.flag(False); w2.u(1032 - 1024, 7); w2.u(2, 5); w2.string("MInfo"); w2.string("Map2")
        w2.flag(False); w2.flag(False); w2.flag(False)
        w3 = BitWriter()
        w3.u(0, 2); w3.flag(True)
        w3.flag(True); w3.flag(False); w3.u(1107 - 1024, 7); w3.u(0, 12); w3.u(0, 5); w3.string("Match started.")
        w3.flag(False); w3.flag(False); w3.flag(False)
        w4 = BitWriter()
        w4.u(0, 2); w4.flag(True)
        w4.flag(True); w4.flag(False); w4.u(1107 - 1024, 7); w4.u(0, 12); w4.u(0, 5); w4.string("Ada captured the Blue flag!")
        w4.flag(False); w4.flag(False); w4.flag(False)
        recording = bytearray(8)
        for ms, pkt in [(100, w1.to_bytes()), (2000, w2.to_bytes()), (3000, w3.to_bytes()), (4000, w4.to_bytes())]:
            recording.extend(struct.pack("<IBH", ms, 255, len(pkt)) + pkt)
        recording.extend(struct.pack("<I", 0xffffffff))
        matches = run_index(recording)["Info"]["Matches"]
        self.assertEqual(len(matches), 2)
        self.assertEqual(matches[0]["Scores"], {"0": 3, "1": 2})
        self.assertEqual(matches[1]["Scores"], {})
        self.assertEqual(matches[1]["Caps"], {"0": 1})

    def test_damaged_truncated_server_info_and_round(self):
        # Two stray bytes between records and a file cut inside its last record, as in Demo/Dys_Vs_KrAzY.rec
        recording = bytearray(8)
        calls = [("SVInfo", "1.11", "Test Host", "base", "info", "0"), ("MidAirDisc", "Ada", "Bea", "1.2"),
                 ("cp", "<jc>Adrenaline has won the game", "5"), ("MidAirNade", "Bea", "Ada")]
        for index, args in enumerate(calls, 1):
            packet = message_packet(args)
            recording.extend(struct.pack("<IBH", 100 * index, 255, len(packet)) + packet)
            if index == 2:
                recording.extend(b"\x07\x00")
        result = run_index(bytes(recording[:-3]))
        self.assertEqual(result["Decoded"], 3)
        self.assertIn("damaged", result["Warning"].lower())
        self.assertEqual(result["Info"]["ServerVersion"], "1.11")
        self.assertEqual([m["Kind"] for m in result["Marks"] if m["Kind"] in ("Midair", "Round")], ["Midair", "Round"])

    def test_new_wire_events_and_scene(self):
        recording = bytearray(struct.pack("<II", 2048, 2049))
        for ms, packet in scene_and_wire_packets():
            recording.extend(struct.pack("<IBH", ms, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))
        result = run_index(recording)
        self.assertEqual(result["Decoded"], 2)
        self.assertIsNone(result["Warning"])
        scene = result["Scene"]
        self.assertEqual(len(scene["Players"]), 1)
        self.assertEqual(scene["Players"][0]["Name"], "Ada")
        self.assertEqual(len(scene["Actors"]), 1)
        actor = scene["Actors"][0]
        self.assertEqual(actor["Kind"], "Player")
        self.assertEqual(actor["ClientId"], 2048)
        self.assertEqual(len(actor["Samples"]), 2)
        self.assertEqual(int(actor["Samples"][1][6]) & 2, 2)  # jetting bit set
        self.assertEqual(len(scene["Controls"]), 1)
        self.assertEqual(scene["Controls"][0][1], 0)  # PlayerControl
        self.assertIn("female1/dsgst1", scene["SoundFiles"])
        self.assertEqual(len(scene["Sounds"]), 1)

    def test_weather(self):
        # Rain arrives at 1 s, turns its wind at 2 s and is switched off at 3 s: two spells, the second with new wind.
        def snowfall(new, wind, off):
            w = BitWriter()
            w.u(0, 2); w.flag(False); w.flag(False)  # no rates, events or control
            w.flag(True); w.flag(False); w.u(0, 3)
            w.flag(True); w.u(3, 3); w.flag(False)
            if new: w.u(534, 10)
            w.flag(new)
            if new: w.f32(0.5)
            w.flag(wind is not None)
            for v in wind or (): w.f32(v)
            w.flag(off); w.flag(True)  # suspended, rain
            w.flag(False)
            return w.to_bytes()
        recording = bytearray(struct.pack("<II", 2048, 2049))
        for ms, packet in ((1000, snowfall(True, (1, 2, -75), False)), (2000, snowfall(False, (4, 2, -75), False)),
                           (3000, snowfall(False, None, True)), (4000, snowfall(False, None, True))):
            recording.extend(struct.pack("<IBH", ms, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))
        result = run_index(recording)
        self.assertIsNone(result["Warning"])
        self.assertEqual(result["Scene"].get("Weather"), [[1000, 2000, 2, 0.5, 1, 2, -75], [2000, 3000, 2, 0.5, 4, 2, -75]])

    def test_hit_leaves_the_path_alone(self):
        # Damage between two moves is kept apart from the samples, where it would stand the player still until the next one.
        hit = BitWriter()
        hit.u(0, 2); hit.flag(False); hit.flag(False)  # no rates, events or control
        hit.flag(True); hit.flag(False); hit.u(0, 3)
        hit.flag(True); hit.u(2, 3); hit.flag(False)
        for _ in range(6): hit.flag(False)  # base, shield, threads, fade, datablock, mount
        hit.flag(True); hit.flag(False); hit.u(21, 6)  # alive, a third damaged
        for _ in range(6): hit.flag(False)  # move, animation, recharge, pda, crouch, images
        hit.flag(False)
        first, second = (p for _, p in scene_and_wire_packets())
        def player(*packets):
            recording = bytearray(struct.pack("<II", 2048, 2049))
            for ms, packet in packets: recording.extend(struct.pack("<IBH", ms, 255, len(packet)) + packet)
            result = run_index(recording + struct.pack("<I", 0xffffffff))
            self.assertIsNone(result["Warning"])
            actor, = [a for a in result["Scene"]["Actors"] if a["Kind"] == "Player"]
            return actor
        whole, hurt = player((100, first), (2500, second)), player((100, first), (1500, hit.to_bytes()), (2500, second))
        self.assertEqual(hurt["Samples"], whole["Samples"])
        self.assertEqual((whole["Damage"], hurt["Damage"]), ([], [[1500, 0.33]]))

    def test_turret_samples(self):
        # A turret seen open at 1 s, with shots before it that don't count; it shoots at 2 s, starts to close at 3 s, is back
        # at 0 at 4 s and opens again at 5 s. At 6 s the recorder steers it, half a turn round and 0.25 rad down; the next
        # shot and the next aim are theirs, and at 7 s it aims by itself again.
        def turret(new=False, rot=None, elev=None, fire=None, state=None, steer=None):
            w = BitWriter()
            w.u(0, 2); w.flag(False); w.flag(steer is not None)  # no rates or events; control
            if steer:
                w.u(0, 3); w.flag(False); w.u(0, 32); w.flag(True); w.u(0, 8); w.u(3, 10)  # mode, scores, ack, flash, ghost
                w.f32(steer[0]); w.f32(steer[1]); w.u(steer[2], 2); w.flag(False); w.u(3, 4); w.f32(200)
                w.flag(False); w.flag(False)  # inventory
                w.flag(True); w.flag(False); w.u(0, 3); w.flag(True); w.u(3, 3); w.flag(False); w.flag(True); w.flag(False)
                return w.to_bytes()  # its ghost update: skipped
            w.flag(True); w.flag(False); w.u(0, 3)
            w.flag(True); w.u(3, 3); w.flag(False)
            if new: w.u(514, 10)
            w.flag(False)
            for _ in range(4): w.flag(False)  # base, shield, threads, fade
            w.flag(new)
            if new:
                for v in (10, 20, 5, 0, 0, 1): w.f32(v)
            for _ in range(3): w.flag(False)  # damage, target, datablock
            for value, bits in ((rot, 8), (elev, 8), (fire, 2), (state, 4)):
                w.flag(value is not None)
                if value is not None: w.u(value, bits)
            w.flag(False)  # sustained fire
            w.flag(False)
            return w.to_bytes()
        recording = bytearray(struct.pack("<II", 2048, 2049))
        for ms, packet in ((1000, turret(True, 51, 102, 3, 3)), (2000, turret(fire=0)), (2500, turret()), (3000, turret(state=1)),
                           (4000, turret(rot=0)), (4500, turret(state=0)), (5000, turret(state=2)),
                           (6000, turret(steer=(math.pi, -0.25, 0))), (6500, turret(steer=(-math.pi / 2, 0.5, 1))), (7000, turret(rot=51, elev=102))):
            recording.extend(struct.pack("<IBH", ms, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))
        result = run_index(recording)
        self.assertIsNone(result["Warning"])
        fixture, = result["Scene"]["Statics"]
        ago = -1000000
        self.assertEqual(fixture.get("Turret"), [
            [1000, 0.2, 0.4, 3, ago, ago], [2000, 0.2, 0.4, 3, ago, 2000], [3000, 0.2, 0.4, 1, ago, 2000],
            [4000, 0, 0.4, 1, 4000, 2000], [4500, 0, 0.4, 0, 4000, 2000], [5000, 0, 0.4, 2, 5000, 2000],
            [6000, 0.5, -0.25, 3, 5000, 2000, 1], [6500, 0.75, 0.5, 3, 5000, 6500, 1], [7000, 0.2, 0.4, 3, 5000, 6500]])
        self.assertEqual([c[:8] for c in result["Scene"]["Controls"]], [
            [6000, 3, 3, 10, 20, 5, 4.142, -0.25], [6500, 3, 3, 10, 20, 5, 5.712, 0.5]])

    def test_door_on_its_path(self):
        # A door sends no position, only its path and how far along it is. Seen closed at 1 s; at 2 s it is halfway to the
        # next waypoint and fading out, at 2.2 s there; at 3 s it fades in from where the fade out had got to.
        def door(new=False, waypoint=None, fade=None, path=False, destroyed=False):
            w = BitWriter()
            w.u(0, 2); w.flag(path)  # no rates; events
            if path:
                w.flag(True); w.flag(False); w.u(1112 - 1024, 7); w.u(7, 6); w.u(1, 8); w.u(0, 8)  # the one Moveable block
                w.u(0, 8)
                for text in ("", "Door", "door", ""): w.string(text)
                w.u(0, 8 + 8 + 8 + 8 + 32 + 32 + 16 + 1 + 8 + 2 + 3 + 4 * 8); w.f32(2)  # ..., 2 m/s
                w.flag(True); w.flag(False); w.u(1061 - 1024, 7)  # SimPath
                w.flag(True); w.u(0, 10); w.u(5, 32); w.flag(True); w.flag(False); w.u(2, 32)
                for v in (0, 0, 1, 0, 0, 4, 0, 0, 0, 10, 20, 5) + (0, 0, 0, 0, 0, 0, 0, 0, 1, 10, 20, 9): w.f32(v)
                w.flag(False)
            w.flag(False)  # no control
            w.flag(True); w.flag(False); w.u(0, 3)
            w.flag(True); w.u(3, 3); w.flag(False)
            if new: w.u(544, 10)
            w.flag(False); w.flag(False); w.flag(False)  # base, shield, threads
            w.flag(fade is not None)
            if fade is not None: w.flag(fade)
            w.flag(False); w.flag(destroyed)  # place, damage
            if destroyed: w.flag(False); w.flag(False); w.u(63, 6)
            w.flag(False)  # target
            if new: w.u(0, 2)
            w.flag(new)
            if new: w.u(5, 8)
            w.flag(waypoint is not None)
            if waypoint: w.u(waypoint[0], 4); w.f32(waypoint[1])
            w.flag(False)  # state
            w.flag(False)
            return w.to_bytes()
        recording = bytearray(struct.pack("<II", 2048, 2049))
        for ms, packet in ((1000, door(True, (0, 0), path=True)), (1500, door()), (2000, door(False, (0, 1), False)),
                           (2200, door(False, (1, 0), False)), (3000, door(fade=True, destroyed=True))):
            recording.extend(struct.pack("<IBH", ms, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))
        result = run_index(recording)
        self.assertIsNone(result["Warning"])
        fixtures = result["Scene"]["Statics"]
        self.assertEqual([(s["X"], s["Y"], s["Z"], s["StartMs"]) for s in fixtures], [(10, 20, 5, 0)])
        self.assertEqual(fixtures[0]["Moves"], [
            [1000, 10, 20, 5, 0, 0, 0, 0, 0], [2000, 10, 20, 7, 0, 0, 0.5, 1, 2000],
            [2200, 10, 20, 9, 0, 0, 1, 1, 2000], [3000, 10, 20, 9, 0, 0, 1, 2, 1500]])
        self.assertEqual((fixtures[0]["Damage"], fixtures[0]["Solid"]), ([[1000, 0, 0], [3000, 1, 2]], True))

    def test_fixtures_have_the_name_the_crosshair_shows(self):
        # A station the server's sensors track: at 1 s its key has no name yet, so it goes by its datablock's; at 2 s the
        # name comes, at 3 s the other team takes it. One without a key is no target.
        def station(new=(), name=None, team=None):
            w = BitWriter()
            w.u(0, 2); w.flag(bool(new) or name is not None)  # no rates; events
            if new:
                w.flag(True); w.flag(False); w.u(1112 - 1024, 7); w.u(4, 6); w.u(1, 8); w.u(0, 8)  # the one StaticShape block
                w.u(0, 8)
                for text in ("M_station", "Station Supply Unit", "inventory_sta", ""): w.string(text)
                w.u(0, 8 + 8 + 8 + 8 + 32 + 32 + 16 + 1 + 8 + 2)
            if name is not None: w.flag(True); w.flag(False); w.u(1117 - 1024, 7); w.u(6, 7); w.string(name)
            if new or name is not None: w.flag(False)
            w.flag(False)  # no control
            w.flag(True); w.flag(False); w.u(0, 3)
            for index, x, key in new or ((3, None, None),):
                w.flag(True); w.u(index, 3); w.flag(False)
                if new: w.u(545, 10)
                w.flag(team is not None)
                if team is not None: w.u(team, 4); w.flag(False); w.flag(False)
                for _ in range(3): w.flag(False)  # shield, threads, fade
                w.flag(bool(new))
                if new:
                    for v in (x, 20, 5, 0, 0, 0): w.f32(v)
                for _ in range(2): w.flag(False)  # damage, target
                w.flag(bool(new))
                if new:
                    w.u(0, 2); w.flag(key is not None)
                    if key is not None: w.u(key, 7)
            w.flag(False)
            return w.to_bytes()
        recording = bytearray(struct.pack("<II", 2048, 2049))
        for ms, packet in ((1000, station(((3, 10, 6), (4, 50, None)), team=0)), (2000, station(name="Inventory Station")), (3000, station(team=1))):
            recording.extend(struct.pack("<IBH", ms, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))
        result = run_index(recording)
        self.assertIsNone(result["Warning"])
        self.assertEqual([(s["X"], s["Icon"], s["Targets"] and [(t["Ms"], t["Team"], t["Name"]) for t in s["Targets"]]) for s in result["Scene"]["Statics"]], [
            (10, "M_station", [(1000, 0, "Station Supply Unit"), (2000, 0, "Inventory Station"), (3000, 1, "Inventory Station")]), (50, None, None)])

    def test_sounds_carry_their_range_and_place(self):
        w = BitWriter(); w.u(0, 2); w.flag(True)
        def event(tag): w.flag(True); w.flag(False); w.u(tag - 1024, 7)
        for block, flags, least, most in ((0, 32, 10.0, 70.0), (1, 32, None, 500.0), (2, 0, None, None)):
            event(1112); w.u(0, 6); w.u(3, 8); w.u(block, 8)  # SoundProfile
            w.u(flags, 6); w.u(0, 10)
            for _ in range(4): w.flag(False)  # cone
            for distance in (least, most):
                w.flag(distance is not None)
                if distance is not None: w.f32(distance)
        for block, wav, profile in ((0, "far.wav", 1), (1, "menu.wav", 2)):
            event(1112); w.u(1, 6); w.u(2, 8); w.u(block, 8)  # Sound
            w.string(wav); w.u(0, 6); w.u(profile + 1, 8)
        event(1119); w.u(0, 7); w.string("pain")  # Voice of slot 0
        event(1119); w.u(5, 7); w.string("pain")  # a player the client has no body for
        event(1116); w.u(1, 8); w.flag(True); w.u(128, 8); w.u(128, 8); w.flag(False); w.u(256, 9)  # LocSound overhead
        event(1120); w.u(7, 10); w.u(0, 2); w.u(1, 8)  # Sound of a missing ghost
        event(1120); w.u(2, 10); w.u(0, 2); w.u(2, 8)  # Sound of the player
        w.flag(False); w.flag(False); w.flag(False)
        recording = bytearray(struct.pack("<II", 2048, 2049))
        for ms, packet in scene_and_wire_packets() + [(3000, w.to_bytes())]:
            recording.extend(struct.pack("<IBH", ms, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))
        result = run_index(recording)
        self.assertIsNone(result["Warning"])
        scene = result["Scene"]
        cues = {scene["SoundFiles"][int(c[1])]: (c, scene["SoundRanges"][int(c[1])]) for c in scene["Sounds"] if c[0] == 3000}
        self.assertEqual(sorted(cues), ["far.wav", "female1/pain", "menu.wav"])
        self.assertEqual(sum(c[0] == 3000 for c in scene["Sounds"]), 3)
        voice, reach = cues["female1/pain"]
        self.assertEqual((voice[2:6], reach), ([1, 15, 30, 12], [10, 70]))  # from the speaker, with profile 0
        far, reach = cues["far.wav"]
        self.assertEqual(reach, [30, 500])  # no min sent: the engine's default
        self.assertAlmostEqual(far[5] - 12, 500 * 256 / 511, delta=0.5)  # a fraction of its own range
        self.assertEqual(cues["menu.wav"][1], [0, 0])  # no 3D flag: not placed

    def test_recorder_view_adds_unacknowledged_moves(self):
        # Packet 2 (2500 ms) acknowledges move 1 (Format 1.0 counts from 1: the first record) with yaw 0.5, pitch 0.1.
        # The later moves are the client's prediction: two whole ticks and 3/32 of the newest, pitch clamped to 88°.
        def move(ms, turn, pitch):
            return struct.pack("<IBB", ms, 1, 1) + struct.pack("<ffffBBBBiff", 0, 0, 0, 0, 0, 0, 0, 0, -1, turn, pitch)
        packets = scene_and_wire_packets()
        recording = bytearray(struct.pack("<II", 2048, 2049))
        recording.extend(struct.pack("<IBH", packets[0][0], 255, len(packets[0][1])) + packets[0][1])
        for args in ((2401, 9.0, 9.0), (2433, 0.2, 0.05), (2465, 0.1, 3.0), (2497, 0.3, 1.0)):
            recording.extend(move(*args))
        recording.extend(struct.pack("<IBH", packets[1][0], 255, len(packets[1][1])) + packets[1][1])
        recording.extend(struct.pack("<I", 0xffffffff))
        scene = run_index(recording)["Scene"]
        expected_yaw = 0.5 + 0.2 + 0.1 + 0.3 * 3 / 32
        expected_pitch = 88 * 3.141592653589793 / 180
        control = scene["Controls"][-1]
        self.assertAlmostEqual(control[6], expected_yaw, places=3)
        self.assertAlmostEqual(control[7], expected_pitch, places=3)
        sample = scene["Actors"][0]["Samples"][1]
        self.assertAlmostEqual(sample[4], expected_yaw, places=3)
        self.assertAlmostEqual(sample[5], expected_pitch, places=3)

    def test_recorder_moves_at_the_time_of_its_moves(self):
        # It runs at 20 m/s. Each packet acknowledges a move 100 to 300 ms old: the samples must follow the moves, not
        # the packets.
        def control(ack, x):
            w = BitWriter()
            w.u(0, 2); w.flag(False); w.flag(True)  # no rates, no events, control
            w.u(0, 3); w.flag(False); w.u(ack, 32)  # guiMode, scoresVisible, lastMoveAck
            w.flag(True); w.u(0, 8); w.u(2, 10); w.u(0, 2)  # damage flash, control ghost 2, ping
            w.f32(0.5); w.flag(True)
            for v in (x, 20.0, 5.0, 20.0, 0.0, 0.0): w.f32(v)  # pos, vel
            w.f32(0.1); w.f32(80.0); w.flag(True); w.flag(False); w.u(64, 7); w.flag(False); w.u(0, 4)
            w.flag(False); w.flag(False); w.flag(False)  # inventory, no ghosts
            return w.to_bytes()
        records = [(100, scene_and_wire_packets()[0][1])]
        for i in range(1, 60):
            end = 1000 + 32 * i
            records.append((end - 32, None))
            if i % 4 == 0:
                records.append((end + (100, 250, 300, 180)[i // 4 % 4], control(i, end * 0.02)))
        recording = bytearray(struct.pack("<II", 2048, 2049))
        for ms, packet in sorted(records, key=lambda r: r[0]):
            recording.extend(struct.pack("<IBH", ms, 255, len(packet)) + packet if packet else
                             struct.pack("<IBB", ms, 1, 1) + struct.pack("<ffffBBBBiff", 0, 0, 0, 0, 0, 0, 0, 0, -1, 0, 0))
        recording.extend(struct.pack("<I", 0xffffffff))
        scene = run_index(recording)["Scene"]
        last = 1000 + 32 * 56  # the last acknowledged move
        for name, samples, x in (("camera", scene["Controls"], 3), ("body", scene["Actors"][0]["Samples"][1:], 1)):
            moving = [s for s in samples if s[0] <= last]
            self.assertGreater(len(moving), 10, name)
            for s in moving:
                self.assertAlmostEqual(s[x], s[0] * 0.02, delta=0.05, msg=f"{name} at {s[0]}")

    def test_far_player_moves_between_sparse_updates(self):
        # Two updates 1 s apart, 10 m along: the samples between them follow the path instead of standing still.
        def update(x):
            w = BitWriter()
            w.u(0, 2); w.flag(False); w.flag(False)  # no rates, events or control
            w.flag(True); w.flag(False); w.u(0, 3)
            w.flag(True); w.u(2, 3); w.flag(False)
            for _ in range(7): w.flag(False)  # base, shield, threads, fade, dat, mount, life
            w.flag(True); w.u(16, 5)
            w.f32(x); w.f32(20.0); w.f32(5.0)
            w.flag(True); w.u(10 * 512, 17); w.u(1023, 10); w.u(512, 10); w.flag(False)  # +x
            w.flag(True); w.u(0, 9)
            for _ in range(4): w.u(0, 4)
            for _ in range(3): w.flag(False)
            w.u(100, 7); w.u(0, 4); w.flag(False)
            for _ in range(5): w.flag(False)  # anim, recharge, pda, crouch, images
            w.flag(False)
            return w.to_bytes()
        recording = bytearray(struct.pack("<II", 2048, 2049))
        for ms, packet in ((100, scene_and_wire_packets()[0][1]), (500, update(50.0)), (1500, update(60.0))):
            recording.extend(struct.pack("<IBH", ms, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))
        samples = run_index(recording)["Scene"]["Actors"][0]["Samples"]
        between = [s for s in samples if 500 <= s[0] <= 1500]
        self.assertGreaterEqual(len(between), 10)
        for s in between:
            self.assertAlmostEqual(s[1], 50 + (s[0] - 500) / 100, delta=0.05, msg=f"at {s[0]}")

    def test_modern_150_header(self):
        # 1.50 adds BYTE revision, BYTE schema, UInt32 caps, BYTE tickMs, BYTE snapshotMs after major/minor
        packet = message_packet(("MidAirDisc", "Ada", "Bea", "1.2"))
        record = struct.pack("<IBH", 100, 255, len(packet)) + packet + struct.pack("<I", 0xffffffff)

        def recording(revision=1, schema=1, caps=0):
            head = struct.pack("<IIBB", 2048, 2049 | 0x80000000, 1, 50)
            return head + struct.pack("<BBIBB", revision, schema, caps, 32, 32) + record

        for caps in (0, 1 << 5):  # lag compensation is host-only: no codec, still readable
            result = run_index(recording(caps=caps))
            self.assertEqual((result["Version"], result["Packets"], result["Warning"]), ("1.50", 1, None), caps)
            self.assertEqual([m["Kind"] for m in result["Marks"]], ["Midair"])

        project = Path(__file__).resolve().parents[1]
        for kwargs, needle in (({"caps": (1 << 11) | (1 << 5) | (1 << 1)}, "PRECISION_ANGLES, PLAYER_SNAPSHOTS."),
                               ({"caps": 1 << 20}, "bit 20"), ({"schema": 2}, "schema 2"), ({"revision": 3}, "revision 3")):
            with tempfile.TemporaryDirectory() as folder:
                rec = Path(folder) / "test.rec"
                rec.write_bytes(recording(**kwargs))
                r = subprocess.run(["dotnet", str(project / "bin/Release/net8.0/T1DemoStudio.dll"), "--index", str(rec)],
                                   capture_output=True, text=True)
            self.assertNotEqual(r.returncode, 0, kwargs)
            self.assertIn(needle, r.stderr, kwargs)

    def test_format_12_and_latin1_chat(self):
        # Format 1.2 recording header (streamId with high bit set, major=1, minor=2)
        recording = bytearray(struct.pack("<IIBB", 2048, 2049 | 0x80000000, 1, 2))

        # Packet 1: DataBlock markers (32-bit headers for VersionMinor > 0) for Armor (3) and Grenade (15),
        # PlayerSay with leading high-ASCII char '«' (0xAB), PSC with 27-bit v1.2 prefix, Player with 3-bit v1.2 tail,
        # and Grenade with v1.2 conditional 5-bit prefix.
        w = BitWriter()
        w.u(0, 2)      # no rate updates
        w.flag(True)   # has events
        # DataBlock marker group 3 (Armor) size=1 block=0xffffffff
        w.flag(True); w.flag(False); w.u(1112 - 1024, 7)
        w.u(3, 6); w.u(1, 32); w.u(0xffffffff, 32)
        # DataBlock marker group 15 (Grenade) size=2 block=0xffffffff
        w.flag(True); w.flag(False); w.u(1112 - 1024, 7)
        w.u(15, 6); w.u(2, 32); w.u(0xffffffff, 32)
        # PlayerSay with leading '«' (0xAB) which must NOT be treated as a CRC resource tag
        w.flag(True); w.flag(False); w.u(1107 - 1024, 7)
        w.u(2048, 12); w.u(2, 5); w.string("«sigh»~wdsgst5")
        w.flag(False)  # end events

        # PSC with 27-bit v1.2 prefix, no control object
        w.flag(True)
        w.u(12345, 27)
        w.u(1, 3)      # PlayGuiMode
        w.flag(False)  # scoresVisible
        w.u(1, 32)     # lastMoveAck
        w.flag(False)  # no control ghost

        # Ghosts: Player (ghost 1) + Grenade (ghost 2)
        w.flag(True); w.flag(False); w.u(0, 3)  # idBits=3
        # Ghost 1: Player (536)
        w.flag(True); w.u(1, 3); w.flag(False); w.u(536, 10)
        w.flag(False); w.flag(False); w.flag(False); w.flag(False)  # base, shield, threads, fade
        w.flag(True); w.u(0, 2); w.flag(False)  # dat, ai
        w.flag(False); w.flag(False)            # mount, life
        w.flag(True); w.u(16, 5); w.f32(10.0); w.f32(20.0); w.f32(30.0); w.flag(False); w.flag(True); w.u(0, 9)
        w.flag(False); w.flag(False); w.flag(False); w.flag(False); w.flag(False)  # anim, recharge, pda, crouch, images
        w.u(3, 3)  # v1.2 3-bit player tail

        # Ghost 2: Grenade (601) with v1.2 conditional 5-bit prefix
        w.flag(True); w.u(2, 3); w.flag(False); w.u(601, 10)
        w.flag(True); w.u(23, 5)  # v1.2 initial projectile prefix
        w.flag(True); w.u(15, 4); w.flag(False); w.flag(False)  # GameBase
        w.flag(True); w.flag(True)  # noExplosion=1, init=1
        w.u(1, 2)                   # dat=1 (size 2 -> GroupBits=2)
        w.flag(True); w.u(1, 10)    # shooter=ghost 1
        w.f32(11.0); w.f32(21.0); w.f32(31.0)  # pos
        w.f32(5.0); w.f32(0.0); w.f32(2.0)     # vel
        w.flag(False)  # end ghosts

        pkt = w.to_bytes()
        recording.extend(struct.pack("<IBH", 500, 255, len(pkt)) + pkt)
        recording.extend(struct.pack("<I", 0xffffffff))
        result = run_index(recording)
        self.assertEqual(result["Version"], "1.2")
        self.assertEqual(result["Decoded"], 1)
        self.assertIsNone(result["Warning"])
        kinds = sorted(a["Kind"] for a in result["Scene"]["Actors"])
        self.assertEqual(kinds, ["Player", "Projectile"])
        self.assertIn("«sigh»", result["Marks"][0]["Text"])

    def test_mod_death_messages(self):
        # Renegades' own $deathMsg wording (ModDeathMessages.cs) counts like stock's; a non-death line naming two does not
        w = BitWriter()
        w.u(0, 2); w.flag(True)
        for team, name in enumerate(["Red", "Blue"]):
            w.flag(True); w.flag(False); w.u(1103 - 1024, 7); w.u(0, 32); w.u(team, 32); w.string(name); w.string("base")
        for slot, (name, team) in enumerate([("Ada", 0), ("Bea", 1)]):
            w.flag(True); w.flag(False); w.u(1099 - 1024, 7); w.u(2048 + slot, 32); w.flag(False)
            w.string(name); w.string("base"); w.string("female1"); w.u(0, 1); w.u(0, 32); w.flag(True); w.u(team, 3)
        w.flag(False); w.flag(False); w.flag(False)
        packets = [w.to_bytes()]
        for text in ["Bea sends Ada home in a small cardboard box", "Ada has an attack of the dumbass",
                     "Ada was teamchanged by Bea."]:
            s = BitWriter()
            s.u(0, 2); s.flag(True)
            s.flag(True); s.flag(False); s.u(1107 - 1024, 7); s.u(0, 12); s.u(0, 5); s.string(text)
            s.flag(False); s.flag(False); s.flag(False)
            packets.append(s.to_bytes())
        recording = bytearray(8)
        for index, packet in enumerate(packets, 1):
            recording.extend(struct.pack("<IBH", 100 * index, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))
        facts = run_index(recording, "--facts")
        deaths = [(e["Type"], e.get("Player"), e.get("Other"), e.get("Detail")) for e in facts["Events"]
                  if e["Type"] in ("kill", "suicide", "death", "teamkill")]
        self.assertEqual(deaths, [("kill", "Bea", "Ada", "Xplosv"), ("suicide", "Ada", None, "Suicide")])

    def test_duel_results(self):
        # DuelMOD.cs: "W has triumphed over L!" (type 1), with optional bracketed stats; both must be players
        w = BitWriter()
        w.u(0, 2); w.flag(True)
        for slot, name in enumerate(["Ada", "OpTioN!"]):
            w.flag(True); w.flag(False); w.u(1099 - 1024, 7); w.u(2048 + slot, 32); w.flag(False)
            w.string(name); w.string("base"); w.string("female1"); w.u(0, 1); w.u(0, 32); w.flag(True); w.u(0, 3)
        w.flag(False); w.flag(False); w.flag(False)
        packets = [w.to_bytes()]
        for text in ["Ada has triumphed over OpTioN!!",
                     "OpTioN! has triumphed over Ada! (Health: 68.83% Ammo: 143.% Accuracy: 37% 00:14)",
                     "Ada has triumphed over OpTioN!! (00:15)", " has triumphed over Ada!", "Red (3) has triumphed over Blue (1) !"]:
            s = BitWriter()
            s.u(0, 2); s.flag(True)
            s.flag(True); s.flag(False); s.u(1107 - 1024, 7); s.u(0, 12); s.u(1, 5); s.string(text)
            s.flag(False); s.flag(False); s.flag(False)
            packets.append(s.to_bytes())
        recording = bytearray(8)
        for index, packet in enumerate(packets, 1):
            recording.extend(struct.pack("<IBH", 100 * index, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))
        facts = run_index(recording, "--facts")
        self.assertEqual([(e["Player"], e["Other"], e.get("Detail")) for e in facts["Events"] if e["Type"] == "duel"],
                         [("Ada", "OpTioN!", None), ("OpTioN!", "Ada", "Health: 68.83% Ammo: 143.% Accuracy: 37% 00:14"),
                          ("Ada", "OpTioN!", "00:15")])
        sheet = {p["Name"]: p for p in facts["Matches"][0]["Players"]}
        self.assertEqual((sheet["Ada"]["DuelWins"], sheet["Ada"]["DuelLosses"]), (2, 1))
        self.assertEqual((sheet["OpTioN!"]["DuelWins"], sheet["OpTioN!"]["DuelLosses"]), (1, 2))
        self.assertIn("<td>Duels W/L</td>", run_index(recording)["Info"]["StatsHtml"])

    def test_hunters_flag_returns(self):
        # FlagHunter.cs: each return to the Nexus is a cap; the recorder (Ada) reads "You", others "Teammate/Enemy X"
        w = BitWriter()
        w.u(0, 2); w.flag(True)
        for slot, name in enumerate(["Ada", "Enemy Bea", "Cy"]):
            w.flag(True); w.flag(False); w.u(1099 - 1024, 7); w.u(2048 + slot, 32); w.flag(False)
            w.string(name); w.string("base"); w.string("female1"); w.u(0, 1); w.u(0, 32); w.flag(True); w.u(0, 3)
        w.flag(False); w.flag(False); w.flag(False)
        packets = [w.to_bytes()]
        for kind, text in [(1, "You returned 6 flags for a score of 21!~wflagreturn.wav"), (0, "Enemy Bea has returned 1 flag for a score of 1!"),
                           (0, "Teammate Cy has returned 2 flags for a score of 3!"), (0, "Teammate Dee has returned 2 flags for a score of 3!")]:
            s = BitWriter()
            s.u(0, 2); s.flag(True)
            s.flag(True); s.flag(False); s.u(1107 - 1024, 7); s.u(0, 12); s.u(kind, 5); s.string(text)
            s.flag(False); s.flag(False); s.flag(False)
            packets.append(s.to_bytes())
        recording = bytearray(struct.pack("<II", 2048, 2049))
        for index, packet in enumerate(packets, 1):
            recording.extend(struct.pack("<IBH", 100 * index, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))
        facts = run_index(recording, "--facts")
        # "Enemy Bea" is a player's whole name, so its prefix stays; Dee was never in the roster
        self.assertEqual([(e["Player"], e["Other"], e["Detail"]) for e in facts["Events"] if e["Type"] == "cap"],
                         [("Ada", "21", "6"), ("Enemy Bea", "1", "1"), ("Cy", "3", "2")])
        sheet = {p["Name"]: p["Caps"] for p in facts["Matches"][0]["Players"]}
        self.assertEqual((sheet["Ada"], sheet["Enemy Bea"], sheet["Cy"]), (1, 1, 1))

    def test_carry_bit_without_take_messages(self):
        # Team Rabbit announces no takes: the Player ghost's flag image (100 ms to 2500 ms) is the grab and flag time
        recording = bytearray(struct.pack("<II", 2048, 2049))
        for ms, packet in scene_and_wire_packets(flag_images=(0, -1)):
            recording.extend(struct.pack("<IBH", ms, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))
        facts = run_index(recording, "--facts")
        self.assertEqual([(e["Ms"], e["Type"], e["Player"], e.get("Detail")) for e in facts["Events"] if e["Type"] in ("carry", "grab")],
                         [(100, "carry", "Ada", "2400"), (100, "grab", "Ada", "3d")])
        ada = facts["Matches"][0]["Players"][0]
        self.assertEqual((ada["Name"], ada["Grabs"], ada["Pickups"], ada["FlagMs"]), ("Ada", 1, 0, 2400))

    def test_facts_events_replay_to_the_sheet(self):
        # A CTF run as server messages; the recorder is Ada (slot 2048), so "the enemy flag" is Blue's
        def roster(players):
            w = BitWriter()
            w.u(0, 2); w.flag(True)
            for slot, name, team in players:  # PlayerAdd (1099)
                w.flag(True); w.flag(False); w.u(1099 - 1024, 7); w.u(slot, 32); w.flag(False)
                w.string(name); w.string("base"); w.string("female1"); w.u(0, 1); w.u(0, 32); w.flag(True); w.u(team, 3)
            w.flag(False); w.flag(False); w.flag(False)
            return w.to_bytes()

        w = BitWriter()
        w.u(0, 2); w.flag(True)
        for team, name in enumerate(["Red", "Blue"]):  # TeamAdd (1103)
            w.flag(True); w.flag(False); w.u(1103 - 1024, 7); w.u(0, 32); w.u(team, 32); w.string(name); w.string("base")
        w.flag(False); w.flag(False); w.flag(False)
        packets = [w.to_bytes(), roster([(2048, "Ada", 0), (2049, "Bea", 1), (2050, "Cy", 0)])]
        lines = [(0, "Ada took the Blue flag!~wflag1.wav"), (0, "Bea blasts Ada with a well-placed disc."),
                 (0, "Ada dropped the Blue flag!"), (0, "Cy took the Blue flag!"), (0, "Cy captured the Blue flag!"),
                 (0, "Cy took the Blue flag!"), (0, "Cy dropped the Blue flag!"),
                 (0, "The enemy flag was returned to thier base."), (0, "Ada took the Blue flag!"), (5, "Welcome to the server")]
        for sender, text in lines:
            s = BitWriter()
            s.u(0, 2); s.flag(True)
            s.flag(True); s.flag(False); s.u(1107 - 1024, 7); s.u(sender, 12); s.u(0 if sender == 0 else 1, 5); s.string(text)
            s.flag(False); s.flag(False); s.flag(False)
            packets.append(s.to_bytes())
        packets.append(roster([(2050, "Cyrus", 0)]))
        # Bea leaves and Dee takes her slot in the same packet: a leave and a join, not a rename
        s = BitWriter()
        s.u(0, 2); s.flag(True)
        s.flag(True); s.flag(False); s.u(1100 - 1024, 7); s.u(2049 - 2048, 7)  # PlayerRemove (1100)
        s.flag(True); s.flag(False); s.u(1099 - 1024, 7); s.u(2049, 32); s.flag(False)
        s.string("Dee"); s.string("base"); s.string("female1"); s.u(0, 1); s.u(0, 32); s.flag(True); s.u(1, 3)
        s.flag(False); s.flag(False); s.flag(False)
        packets.append(s.to_bytes())
        packets.append(message_packet(("cp", "<jc><f1>Ada\n\nFlag bonus:  **** Daunting Grab ****", "4")))
        packets.append(message_packet(("BP", "<jc>Your score: 3 points", "2")))
        recording = bytearray(struct.pack("<II", 2048, 0))
        for index, packet in enumerate(packets, 1):
            recording.extend(struct.pack("<IBH", 100 * index, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))

        facts = run_index(recording, "--facts")
        self.assertEqual(facts["Schema"], 1)
        self.assertEqual(len(facts["Sha256"]), 64)
        self.assertNotIn("Events", run_index(recording)["Info"])  # the page's index is unchanged
        sheet = {p["Name"]: p for p in facts["Matches"][0]["Players"]}
        keys = {"kill": "Kills", "grab": "Grabs", "pickup": "Pickups", "drop": "Drops", "cap": "Caps",
                "assist": "Assists", "carrierkill": "CarrierKills"}
        replay = {}
        for e in facts["Events"]:
            if e.get("Match") == 0 and e["Type"] in keys:
                replay[(e["Player"], keys[e["Type"]])] = replay.get((e["Player"], keys[e["Type"]]), 0) + 1
        for name, p in sheet.items():
            for key in keys.values():
                self.assertEqual(p[key], replay.get((name, key), 0), (name, key))
        # The "thier base" auto-return resets Blue's flag, so Ada's last take is a grab, not a pickup
        self.assertEqual((sheet["Ada"]["Grabs"], sheet["Ada"]["Pickups"], sheet["Bea"]["CarrierKills"]), (2, 0, 1))
        self.assertIn({"Type": "flagreset", "Team": 1}, [{k: e[k] for k in ("Type", "Team")} for e in facts["Events"] if e["Type"] == "flagreset"])
        self.assertTrue(any(e["Type"] == "rename" and e["Player"] == "Cyrus" and e["Other"] == "Cy" and e["Client"] == 2050
                            for e in facts["Events"]))
        self.assertEqual([(e["Type"], e["Player"]) for e in facts["Events"] if e.get("Client") == 2049 and e["Type"] in ("join", "leave", "rename")],
                         [("join", "Bea"), ("leave", "Bea"), ("join", "Dee")])
        msgs =[(m["From"], m["Text"]) for m in facts["Messages"]]
        self.assertIn((0, "Ada took the Blue flag!~wflag1.wav"), msgs)
        self.assertIn((5, "Welcome to the server"), msgs)
        self.assertEqual([(p["Kind"], p["Text"]) for p in facts["Prints"]],
                         [("cp", "<jc><f1>Ada\n\nFlag bonus:  **** Daunting Grab ****"), ("bp", "<jc>Your score: 3 points")])

    def test_cut_by_map(self):
        # Map2's file needs the connect-time events without Bea (left), ghost 1 (survives the reset, updated after
        # the new ghost-always phase), and the event sequence renumbered past the dropped events: kept TeamAdd 0,
        # PlayerAdd Ada 1, DataBlock 3 become 0, 1, 2, so MissionReset 6 becomes 3 and PlayerSay 8 becomes 5.
        def ordered(w, seq, tag):
            w.flag(True); w.flag(True); w.flag(False); w.flag(True); w.u(seq, 7); w.u(tag - 1024, 7)

        def player_add(w, seq, slot, name):
            ordered(w, seq, 1099); w.u(2048 + slot, 32); w.flag(False)
            w.string(name); w.string("base"); w.string("female1"); w.u(0, 1); w.u(0, 32); w.flag(True); w.u(0, 3)

        def explosion(w, index, create, always=False):  # Explosion (535): GameBase base=false
            w.flag(True); w.u(index, 3); w.flag(False)
            if create:
                if always: w.u(0, 32)
                w.u(535, 10)
            w.flag(False)

        packets = []
        w = BitWriter(); w.u(0, 2); w.flag(True)
        ordered(w, 0, 1103); w.u(0, 32); w.u(0, 32); w.string("Red"); w.string("base")  # TeamAdd
        player_add(w, 1, 0, "Ada"); player_add(w, 2, 1, "Bea")
        ordered(w, 3, 1112); w.u(30, 6); w.u(0, 8); w.u(255, 8)  # DataBlock: the last group's marker ends the connect phase
        w.flag(False); w.flag(False)
        w.flag(True); w.flag(False); w.u(0, 3); explosion(w, 1, True); explosion(w, 2, True); w.flag(False)
        packets.append((100, w.to_bytes()))
        w = BitWriter(); w.u(0, 2); w.flag(True)
        ordered(w, 4, 1032); w.u(2, 5); w.string("MInfo"); w.string("Map1")
        ordered(w, 5, 1100); w.u(1, 7)  # PlayerRemove Bea
        w.flag(False); write_sensed(w, (0, 5), (3, 2)); w.flag(False)
        packets.append((500, w.to_bytes()))
        w = BitWriter(); w.u(0, 2); w.flag(True)
        ordered(w, 6, 1104)  # MissionReset
        w.flag(False); w.flag(False)
        w.flag(True); w.flag(False); w.u(0, 3); w.flag(True); w.u(2, 3); w.flag(True); w.flag(False)  # delete ghost 2
        packets.append((1000, w.to_bytes()))
        w = BitWriter(); w.u(0, 2); w.flag(True)
        ordered(w, 7, 1032); w.u(2, 5); w.string("MInfo"); w.string("Map2")
        w.flag(False); w.flag(False)
        w.flag(True); w.flag(True); w.u(0, 3); explosion(w, 3, True, always=True); w.flag(False); w.flag(True)  # ghost-always done
        packets.append((1100, w.to_bytes()))
        w = BitWriter(); w.u(0, 2); w.flag(True)
        ordered(w, 8, 1107); w.u(0, 12); w.u(0, 5); w.string("Ada blasts nobody.")
        w.flag(False); write_sensed(w, (0, 4))
        w.flag(True); w.flag(False); w.u(0, 3); explosion(w, 1, False); w.flag(False)
        packets.append((1500, w.to_bytes()))
        recording = bytearray(8)
        for ms, pkt in packets:
            recording.extend(struct.pack("<IBH", ms, 255, len(pkt)) + pkt)
        recording.extend(struct.pack("<I", 0xffffffff))

        project = Path(__file__).resolve().parents[1]
        exe = ["dotnet", str(project / "bin/Release/net8.0/T1DemoStudio.dll")]
        with tempfile.TemporaryDirectory() as folder:
            rec = Path(folder) / "two.rec"
            rec.write_bytes(recording)
            starts = subprocess.check_output(exe + ["--cut", str(rec), folder], text=True).split()[0::2]
            self.assertEqual(starts, ["0", "1000"])
            first, second = (Path(folder) / "two-1.rec").read_bytes(), (Path(folder) / "two-2.rec").read_bytes()
            trace = subprocess.check_output(exe + ["--trace", str(Path(folder) / "two-2.rec"), "0", "99"], text=True)
        self.assertEqual(first, recording[:8 + 2 * 7 + len(packets[0][1]) + len(packets[1][1])] + struct.pack("<I", 0xffffffff))
        self.assertIn("ALL OK", trace)
        self.assertIn("EV MissionReset seq=3", trace)  # TeamAdd 0, PlayerAdd Ada 1, MInfo Map1 2
        self.assertIn("EV PlayerSay seq=5", trace)
        result = run_index(second)
        self.assertIsNone(result["Warning"])
        self.assertEqual(result["Decoded"], result["Packets"])
        self.assertEqual([p["Name"] for p in result["Info"]["Players"]], ["Ada"])
        self.assertEqual([m["Name"] for m in result["Info"]["Missions"]], ["Map2"])
        self.assertEqual([m["Ms"] for m in result["Marks"] if m["Text"] == "Ada blasts nobody."], [500])
        self.assertEqual(result["Scene"]["Sensed"], [[0, 0, 0, 0, 0], [500, 1, 0, 0, 2]])  # the whole list, not the change

    def test_clip_a_time_range(self):
        # 2 to 4 s of a match that went on from 0.1 to 6 s. The player and the recorder's control came before the cut and
        # aren't sent again, so the clip must bring them; the chat from before it must not come along.
        def chat(text):
            w = BitWriter()
            w.u(0, 2); w.flag(True); w.flag(True); w.flag(False); w.u(1107 - 1024, 7)
            w.u(2048, 12); w.u(2, 5); w.string(text)
            w.flag(False); w.flag(False); w.flag(False)
            return w.to_bytes()
        first, control = (p for _, p in scene_and_wire_packets())
        recording = bytearray(struct.pack("<II", 2048, 2049))
        for ms, packet in ((100, first), (1500, control), (1600, chat("too early")), (2500, chat("in time")), (6000, chat("too late"))):
            recording.extend(struct.pack("<IBH", ms, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))
        project = Path(__file__).resolve().parents[1]
        with tempfile.TemporaryDirectory() as folder:
            source, clip = Path(folder) / "a.rec", Path(folder) / "b.rec"
            source.write_bytes(recording)
            subprocess.check_call(["dotnet", str(project / "bin/Release/net8.0/T1DemoStudio.dll"), "--clip", str(source), "2", "4", str(clip)])
            result = run_index(clip.read_bytes())
        self.assertIsNone(result["Warning"])
        self.assertEqual([(m["Ms"], m["Text"]) for m in result["Marks"] if m["Kind"] == "Chat"], [(500, "Ada: in time")])
        actor, = [a for a in result["Scene"]["Actors"] if a["Kind"] == "Player"]
        self.assertEqual(actor["Name"], "Ada")
        self.assertEqual(actor["Samples"][-1][1:4], [15, 30, 12])
        self.assertEqual(result["Scene"]["Controls"][0][:6], [0, 0, 2, 15, 30, 12])

    def test_sensed_players(self):
        # The server sends whom the team's sensors see as changes to the bits, so a cut must bring the ones before it.
        def sees(*changes):
            w = BitWriter()
            w.u(0, 2); w.flag(False)  # no rates or events
            write_sensed(w, *changes)
            w.flag(False)  # no ghosts
            return w.to_bytes()
        recording = bytearray(struct.pack("<II", 2048, 2049))
        for ms, packet in ((100, scene_and_wire_packets()[0][1]), (1500, sees((0, 5), (3, 1 << 31), (4, 9))), (3000, sees((0, 4))),
                           (6000, sees())):
            recording.extend(struct.pack("<IBH", ms, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))
        project = Path(__file__).resolve().parents[1]
        with tempfile.TemporaryDirectory() as folder:
            source, clip = Path(folder) / "a.rec", Path(folder) / "b.rec"
            source.write_bytes(recording)
            subprocess.check_call(["dotnet", str(project / "bin/Release/net8.0/T1DemoStudio.dll"), "--clip", str(source), "2", "4", str(clip)])
            cut = run_index(clip.read_bytes())
        self.assertIsNone(cut["Warning"])
        self.assertEqual(run_index(recording)["Scene"].get("Sensed"), [[100, 0, 0, 0, 0], [1500, 5, 0, 0, 1 << 31], [3000, 1, 0, 0, 1 << 31]])
        self.assertEqual(cut["Scene"]["Sensed"], [[0, 0, 0, 0, 0], [1000, 1, 0, 0, 1 << 31]])

    def test_kill_prints(self):
        # A kill popup print goes in as its own packet before the first later record and reads back as a bottom print;
        # one after the last record is left out, and every original record is kept unchanged.
        recording = bytearray(8)
        for ms, args in [(100, ("MInfo", "Map1")), (300, ("KillUpdate", "Bea", "Ada", "Disc"))]:
            packet = message_packet(args)
            recording.extend(struct.pack("<IBH", ms, 255, len(packet)) + packet)
        recording.extend(struct.pack("<I", 0xffffffff))
        project = Path(__file__).resolve().parents[1]
        exe = ["dotnet", str(project / "bin/Release/net8.0/T1DemoStudio.dll")]
        with tempfile.TemporaryDirectory() as folder:
            rec, prints, out = Path(folder) / "in.rec", Path(folder) / "prints.json", Path(folder) / "out.rec"
            rec.write_bytes(recording)
            prints.write_text(json.dumps([[200, "BP", "<JC><F2>You <F1>killed <F2>Bea", 3], [900, "BP", "late", 3]]))
            subprocess.check_call(exe + ["--prints", str(rec), str(prints), str(out)])
            added = out.read_bytes()
        packet = message_packet(("BP", "<JC><F2>You <F1>killed <F2>Bea", "3"))
        first = 8 + 7 + len(message_packet(("MInfo", "Map1")))
        self.assertEqual(added, recording[:first] + struct.pack("<IBH", 200, 255, len(packet)) + packet + recording[first:])
        result = run_index(added)
        self.assertIsNone(result["Warning"])
        self.assertEqual(result["Decoded"], 3)
        self.assertEqual([(m["Ms"], m["Kind"]) for m in result["Marks"] if m["Kind"] in ("Notice", "Kill")],
                         [(200, "Notice"), (300, "Kill")])


if __name__ == "__main__":
    unittest.main()
