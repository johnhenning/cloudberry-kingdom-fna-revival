from __future__ import annotations

import argparse
import asyncio
from contextlib import suppress
from dataclasses import dataclass
import http.client
import json
import os
from pathlib import Path
import random
import statistics
import subprocess
import time

PROBE = Path(__file__).resolve().parent / 'NetworkMatch.csproj'
parser = argparse.ArgumentParser(description="Run two headless desktop builds through a TCP impairment relay.")
parser.add_argument('game', type=Path, help='Published Linux game directory with content and native libraries')
parser.add_argument('server', type=Path, help='Published .NET lobby server DLL')
parser.add_argument('output', type=Path, help='Directory for test logs')
parser.add_argument('scenarios', nargs='+', metavar='MODE:PROFILE:2:VISIBILITY')
args = parser.parse_args()
DOTNET = os.environ.get('DOTNET', 'dotnet')
SERVICE = args.server.resolve()
game = args.game.resolve()
GAME = game / 'NetworkMatch.dll'
WORK = args.output.resolve()
WORK.mkdir(parents=True, exist_ok=True)
subprocess.run([DOTNET, 'build', PROBE, f'-p:GameDirectory={game}', '-o', game], check=True)
ENV = {**os.environ, 'SDL_VIDEODRIVER':'offscreen', 'SDL_AUDIODRIVER':'dummy',
       'FNA3D_FORCE_DRIVER':'OpenGL', 'LIBGL_ALWAYS_SOFTWARE':'1', 'LP_NUM_THREADS':'2',
       'Logging__LogLevel__Default':'Warning', 'NO_PROXY':'127.0.0.1'}

@dataclass(frozen=True)
class Profile:
    delay_ms: float = 0
    jitter_ms: float = 0
    stall_ms: int = 0
    cut: bool = False

PROFILES = {
    'baseline': Profile(),
    'lan': Profile(2.5, 1.5),
    'busy': Profile(10, 4, 450),
    'slow': Profile(30, 10),
    'rtt30': Profile(15),
    'rtt60': Profile(30),
    'rtt100': Profile(50),
    'rtt150': Profile(75),
    'rtt250': Profile(125),
    'cut': Profile(2.5, 1.5, cut=True),
    'host-cut': Profile(2.5, 1.5, cut=True),
    'server-cut': Profile(2.5, 1.5, cut=True),
}

class Relay:
    def __init__(self, upstream, profile):
        self.upstream = upstream
        self.profile = profile
        self.closed = False
        self.pause_until = 0
        self.writers = set()
        self.rng = random.Random(24986)

    async def listen(self):
        self.server = await asyncio.start_server(self.connect, '127.0.0.1', 0)
        self.port = self.server.sockets[0].getsockname()[1]

    async def connect(self, client_reader, client_writer):
        self.writers.add(client_writer)
        try:
            if self.closed:
                return
            upstream_reader, upstream_writer = await asyncio.open_connection('127.0.0.1', self.upstream)
            self.writers.add(upstream_writer)
            try:
                tasks = [
                    asyncio.create_task(self.forward(client_reader, upstream_writer)),
                    asyncio.create_task(self.forward(upstream_reader, client_writer)),
                ]
                await asyncio.wait(tasks, return_when=asyncio.FIRST_COMPLETED)
                for task in tasks:
                    task.cancel()
                await asyncio.gather(*tasks, return_exceptions=True)
            finally:
                upstream_writer.close()
                self.writers.discard(upstream_writer)
        finally:
            self.writers.discard(client_writer)
            client_writer.close()

    async def forward(self, reader, writer):
        while data := await reader.read(65536):
            delay = self.profile.delay_ms + self.rng.uniform(-self.profile.jitter_ms, self.profile.jitter_ms)
            if delay > 0:
                await asyncio.sleep(delay/1000)
            while self.pause_until > time.monotonic():
                await asyncio.sleep(max(0, self.pause_until - time.monotonic()))
            writer.write(data)
            await writer.drain()

    def interrupt(self):
        self.pause_until = time.monotonic() + self.profile.stall_ms/1000
        if self.profile.cut:
            self.close()

    def close(self):
        self.closed = True
        self.server.close()
        for writer in self.writers.copy():
            writer.transport.abort()

def probe_rtt(port):
    connection = http.client.HTTPConnection('127.0.0.1', port, timeout=3)
    samples = []
    try:
        for _ in range(9):
            now = time.monotonic_ns()
            connection.request('GET', '/api/v1/lobbies')
            response = connection.getresponse()
            response.read()
            assert response.status == 200
            samples.append((time.monotonic_ns() - now)/1e6)
    finally:
        connection.close()
    return round(statistics.median(samples[2:]), 1)

async def until_file(path, proc, timeout):
    until = time.monotonic() + timeout
    while not path.exists() and time.monotonic() < until and proc.returncode is None:
        await asyncio.sleep(.012)
    return path.exists()

def read_states(coord, slot):
    lines = Path(f'{coord}.{slot}.states').read_text().splitlines()
    return {int(line.split()[0]): line for line in lines}

def read_times(coord, slot):
    lines = Path(f'{coord}.{slot}.time').read_text().splitlines()
    frequency = int(lines[0].split()[1])
    ticks = {}
    press = {}
    applied = {}
    for line in lines[1:]:
        words = line.split()
        if words[0] == 'tick':
            tick, at = map(int, words[1:])
            ticks[tick] = at/frequency
        else:
            player, tick, at = map(int, words[1:])
            if words[0] == 'pressed':
                press[tick] = at/frequency
            else:
                applied.setdefault(player, {})[tick] = at/frequency
    return ticks, press, applied

def summarize(coord, clients, fault):
    states = [read_states(coord, slot) for slot in range(clients)]
    common = sorted(set.intersection(*(set(s) for s in states)))
    diff = [t for t in common if any(state[t] != states[0][t] for state in states[1:])]
    data = [read_times(coord, slot) for slot in range(clients)]
    intervals = []
    hz = []
    for ticks, _, _ in data:
        # Skip initial ready/load transitions, and use the shared tick range.
        span = [(t, at) for t, at in ticks.items() if 180 <= t <= common[-1]]
        deltas = [(second[1] - first[1])*1000 for first, second in zip(span, span[1:])]
        intervals.extend(deltas)
        hz.append((span[-1][0] - span[0][0])/(span[-1][1] - span[0][1]))
    end = {}
    if fault:
        for slot in range(clients):
            for line in (coord.parent/f'{slot}.log').read_text().splitlines():
                if line.startswith('NETCONTINUE '):
                    at = int(line.split()[-1])/1e9
                    end[slot] = round(at-fault, 2)
    presses = []
    for slot, (_, press, _) in enumerate(data):
        for target, (_, _, applied) in enumerate(data):
            if slot == target:
                continue
            edges = applied.get(slot, {})
            for tick, when in press.items():
                if tick < 170:
                    continue
                if match := next((edges[n] for n in range(tick+1, tick+5) if n in edges), None):
                    presses.append((match-when)*1000)
    costs = []
    for slot in range(clients):
        for line in (coord.parent / f'{slot}.log').read_text().splitlines():
            if line.startswith('NETCOST '):
                cpu, upload, download = map(float, line.split()[2:])
                costs.append({'cpu_cores': cpu, 'upload_payload_Bps': upload, 'download_payload_Bps': download})
    summary = {'costs': costs, 'compared':len(common), 'mismatches':len(diff), 'first_diff':diff[:3],
               'sim_steps_per_second':round(statistics.mean(hz),1),
               'p95_step_ms':round(statistics.quantiles(intervals,n=20)[18],1),
               'longest_step_ms':round(max(intervals),1),
               'remote_press_median_ms':round(statistics.median(presses),1) if presses else None,
               'measured_remote_presses':len(presses), 'continuation_sec':end}
    if diff:
        summary['sample_diff'] = [s[diff[0]] for s in states]
    return summary

async def trial(port, mode, name, count, visibility):
    profile = PROFILES[name]
    case = WORK / f'{mode}-{name}-{count}-{visibility}'
    case.mkdir(exist_ok=True)
    coord = case/'room'
    for transient in case.glob('room*'):
        transient.unlink()
    relay = Relay(port, profile)
    await relay.listen()
    procs = []
    disconnect_time = None
    tasks = []
    try:
        rtt = await asyncio.to_thread(probe_rtt, relay.port)
        print(f'RUN {mode} {name} {count} {visibility}, guest median probe RTT {rtt} ms', flush=True)
        for slot in range(count):
            if slot == 1:
                if not await until_file(coord, procs[0], 27):
                    raise RuntimeError('host never created the room')
            if slot > 1:
                if not await until_file(Path(f'{coord}.joined.{slot-1}'), procs[slot-1], 26):
                    raise RuntimeError('guest never joined')
            profile_path = case/f'data-{slot}'
            profile_path.mkdir(exist_ok=True)
            with (case/f'{slot}.log').open('w') as log:
                proc = await asyncio.create_subprocess_exec(
                    DOTNET, GAME, mode, str(slot), coord, str(count), name, visibility,
                    env={**ENV, 'XDG_DATA_HOME':str(profile_path),
                         'CLOUDBERRY_LOBBY_URL':f"http://127.0.0.1:{port if (name != 'server-cut' and slot == (1 if name == 'host-cut' else 0)) else relay.port}"},
                    stdout=log, stderr=asyncio.subprocess.STDOUT,
                )
            procs.append(proc)

        async def inject():
            nonlocal disconnect_time
            if await until_file(Path(f'{coord}.fault'), procs[0], 58):
                disconnect_time = time.monotonic()
                relay.interrupt()
                print(f'INJECT {name} {"link cut" if profile.cut else f"{profile.stall_ms} ms outage"}', flush=True)

        if profile.stall_ms or profile.cut:
            tasks.append(asyncio.create_task(inject()))
        statuses = await asyncio.wait_for(asyncio.gather(*(p.wait() for p in procs)), 85)
        if any(statuses):
            raise RuntimeError(f'Game exits {statuses}. See {case}.')
        summary = summarize(coord, count, disconnect_time)
        print(json.dumps({'profile':name,'mode':mode,'clients':count,'visibility':visibility,
                          'guest_rtt_ms':rtt,**summary}), flush=True)
        if summary['mismatches'] or summary['compared'] < 50:
            raise RuntimeError(f'Simulation comparison failed. See {case}.')
    finally:
        relay.close()
        await relay.server.wait_closed()
        for t in tasks:
            t.cancel()
        for p in procs:
            if p.returncode is None:
                p.terminate()
                await p.wait()

async def main():
    process = await asyncio.create_subprocess_exec(
        DOTNET,SERVICE,'--urls','http://127.0.0.1:0', env={**ENV,'Logging__LogLevel__Default':'Information',
        'Logging__LogLevel__Microsoft.AspNetCore':'Warning'},
        stdout=asyncio.subprocess.PIPE,stderr=asyncio.subprocess.STDOUT)
    try:
        while line := await asyncio.wait_for(process.stdout.readline(), 10):
            if b'Now listening on:' in line:
                port = int(line.rsplit(b':',1)[1])
                break
        else:
            raise RuntimeError('server failed to start')
        for action in args.scenarios:
            mode,name,count,visibility = action.split(':')
            if count != '2':
                parser.error('This harness currently runs two rendered game instances.')
            await trial(port, mode, name, int(count), visibility)
    finally:
        if process.returncode is None:
            process.terminate()
            await process.wait()

asyncio.run(main())
