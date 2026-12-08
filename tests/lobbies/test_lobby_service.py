from concurrent.futures import ThreadPoolExecutor
import json
from pathlib import Path
import queue
import subprocess
import threading
import unittest
from urllib.error import HTTPError
from urllib.request import Request, urlopen


ROOT = Path(__file__).resolve().parents[2]
PROJECT = ROOT / "LobbyServer" / "CloudberryKingdom.LobbyServer.csproj"
CLIENT_CHECKS = ROOT / "tests/lobbies/ClientChecks/ClientChecks.csproj"


class LobbyServiceTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        subprocess.run(["dotnet", "build", PROJECT, "-c", "Release"], cwd=ROOT, check=True)
        dll = PROJECT.parent / "bin/Release/net10.0/CloudberryKingdom.LobbyServer.dll"
        server = subprocess.Popen(
            ["dotnet", dll, "--urls", "http://127.0.0.1:0"],
            cwd=ROOT,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            text=True,
        )

        def stop():
            if server.poll() is None:
                server.terminate()
                try:
                    server.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    server.kill()
                    server.wait()
            server.stdout.close()

        log = queue.Queue()

        def read_log():
            for line in server.stdout:
                log.put(line)
            log.put(None)

        cls.addClassCleanup(stop)
        threading.Thread(target=read_log, daemon=True).start()
        while (line := log.get(timeout=15)) is not None:
            if "Now listening on:" in line:
                cls.base_url = line.split("Now listening on:", 1)[1].strip() + "/api/v1/lobbies"
                return
        raise RuntimeError("Lobby server exited before listening")

    def request(self, method, path="", body=None, token=None, expected=200):
        headers = {}
        if token:
            headers["Authorization"] = f"Bearer {token}"
        if body is not None:
            headers["Content-Type"] = "application/json"
            body = json.dumps(body).encode()
        request = Request(self.base_url + path, data=body, headers=headers, method=method)
        try:
            response = urlopen(request, timeout=5)
        except HTTPError as error:
            response = error
        with response:
            self.assertEqual(response.status, expected, response.read() if response.status != expected else None)
            payload = response.read()
            return json.loads(payload) if payload else None

    def host(self, visibility, name="Host"):
        host = self.request("POST", body={"name": name, "visibility": visibility})
        self.assertEqual(host["slot"], 0)
        self.assertEqual(host["lobby"]["capacity"], 4)
        return host

    def test_client_accepts_bare_service_address(self):
        address = self.base_url.removesuffix("/api/v1/lobbies").removeprefix("http://")
        subprocess.run(
            ["dotnet", "run", "--project", CLIENT_CHECKS, "-c", "Release", "--", address],
            cwd=ROOT,
            check=True,
        )

    def test_private_lobby_joins_by_code_and_closes_with_host(self):
        host = self.host(0, "Private Host")
        room = "/" + host["lobby"]["id"]
        code = host["lobby"]["joinCode"]
        self.assertRegex(code, r"^[A-HJ-NP-Z2-9]{6}$")
        self.assertNotIn(host["lobby"]["id"], [lobby["id"] for lobby in self.request("GET")])
        self.request("POST", room + "/join", {"name": "Guest"}, expected=404)
        self.request("GET", room, expected=401)

        guest = self.request("POST", "/join", {"name": "Guest", "code": code.lower()})
        self.assertEqual(guest["slot"], 1)
        self.assertIsNone(guest["lobby"]["joinCode"])
        ready = self.request("PUT", room + "/ready", {"ready": True}, guest["token"])
        self.assertTrue(ready["players"][1]["ready"])
        self.assertTrue(self.request("GET", room, token=host["token"])["players"][1]["ready"])
        self.request("GET", room, token="0" * 64, expected=403)

        self.request("DELETE", room + "/membership", token=host["token"], expected=204)
        self.request("GET", room, token=guest["token"], expected=404)
        self.request("POST", "/join", {"name": "Guest", "code": code}, expected=404)

    def test_public_browser_and_concurrent_slots(self):
        host = self.host(1, "Public Host")
        room_id = host["lobby"]["id"]
        room = "/" + room_id
        listing, = [lobby for lobby in self.request("GET") if lobby["id"] == room_id]
        self.assertEqual(listing, {
            "id": room_id, "hostName": "Public Host", "playerCount": 1, "capacity": 4, "mode": None,
        })

        def join(index):
            try:
                request = Request(
                    self.base_url + room + "/join",
                    data=json.dumps({"name": f"Guest {index}"}).encode(),
                    headers={"Content-Type": "application/json"},
                    method="POST",
                )
                with urlopen(request, timeout=5) as response:
                    return json.load(response)
            except HTTPError as error:
                with error:
                    self.assertEqual(error.status, 409)
                return None

        with ThreadPoolExecutor(max_workers=4) as pool:
            results = list(pool.map(join, range(4)))
        guests = [guest for guest in results if guest is not None]
        self.assertEqual(sorted(guest["slot"] for guest in guests), [1, 2, 3])
        self.assertNotIn(room_id, [lobby["id"] for lobby in self.request("GET")])

        member = guests[0]
        self.request("DELETE", room + "/membership", token=member["token"], expected=204)
        self.request("GET", room, token=member["token"], expected=403)
        listing, = [lobby for lobby in self.request("GET") if lobby["id"] == room_id]
        self.assertEqual(listing["playerCount"], 3)
        replacement = self.request("POST", room + "/join", {"name": "Replacement"})
        self.assertEqual(replacement["slot"], member["slot"])
        self.request("DELETE", room + "/membership", token=host["token"], expected=204)

    def test_invalid_name_code_and_visibility(self):
        self.request("POST", body={"name": "{markup}", "visibility": 1}, expected=400)
        self.request("POST", body={"name": "Player", "visibility": 2}, expected=400)
        self.request("POST", "/join", {"name": "Player", "code": "12"}, expected=400)


    def test_mode_specific_lobbies_and_playable_match_frames(self):
        for mode, visibility in [(1, 1), (2, 0)]:
            with self.subTest(mode=mode):
                host = self.request("POST", body={"name": "Lan-Host", "visibility": visibility, "mode": mode})
                room_id = host["lobby"]["id"]
                room = "/" + room_id
                code = host["lobby"]["joinCode"]
                self.assertNotIn(room_id, [listing["id"] for listing in self.request("GET", "?mode=" + str(3-mode))])
                listings = self.request("GET", "?mode=" + str(mode))
                self.assertEqual(any(listing["id"] == room_id for listing in listings), bool(visibility))
                self.request("POST", "/join", {"name": "Other", "code": code, "mode": 3-mode}, expected=409)
                if visibility:
                    guest = self.request("POST", room + "/join", {"name": "Guest_2", "mode": mode})
                else:
                    guest = self.request("POST", "/join", {"name": "Guest_2", "code": code, "mode": mode})
                self.assertEqual([player["name"] for player in guest["lobby"]["players"]], ["Lan-Host", "Guest_2"])
                setup = {"storyLevel": 7, "levelSeed": None if mode == 1 else "s:12;l:4000;"}
                self.request("POST", room + "/match", setup, guest["token"], expected=403)
                self.request("POST", room + "/match", setup, host["token"], expected=409)
                for member in [host, guest]:
                    self.request("PUT", room + "/ready", {"ready": True}, member["token"])
                match = self.request("POST", room + "/match", setup, host["token"])["match"]
                self.assertEqual(match["levelSeed"], setup["levelSeed"])
                self.assertEqual(match, self.request("GET", room, token=guest["token"])["match"])
                self.assertNotIn(room_id, [listing["id"] for listing in self.request("GET")])
                self.request("POST", "/join", {"name": "Late", "code": code, "mode": mode}, expected=409)

                def frame(member, tick, x, expected=200):
                    return self.request("PUT", room + "/frame", {
                        "tick": tick, "input": {"x": x, "y": 0, "buttons": 1},
                    }, member["token"], expected=expected)

                self.assertIsNone(frame(host, 0, 100)["inputs"])
                frame(host, 1, 189, expected=409)
                self.assertEqual([pad["x"] for pad in frame(guest, 0, -400)["inputs"]], [100, -400, 0, 0])
                self.assertIsNone(frame(guest, 1, 90)["inputs"])
                self.assertEqual([pad["x"] for pad in frame(host, 0, 0)["inputs"]], [100, -400, 0, 0])
                self.assertEqual([pad["x"] for pad in frame(host, 1, 80)["inputs"]], [80, 90, 0, 0])
                self.assertEqual([pad["x"] for pad in frame(guest, 1, 0)["inputs"]], [80, 90, 0, 0])
                frame(host, 0, 0, expected=409)
                self.request("DELETE", room + "/membership", token=guest["token"], expected=204)
                frame(host, 2, 0, expected=404)
