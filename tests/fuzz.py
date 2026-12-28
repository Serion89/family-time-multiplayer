"""Connects to the test host with garbage, half-open and oversized traffic, then joins properly and sends broken
game packets. The host must keep running and must drop whoever sends them."""
import hashlib, os, random, socket, struct, sys, time, traceback

port, folder = int(sys.argv[1]), sys.argv[2]


def finish(text):
    with open(os.path.join(folder, "fuzz_done.tmp"), "w") as f:
        f.write(text)
    os.replace(os.path.join(folder, "fuzz_done.tmp"), os.path.join(folder, "fuzz_done.sig"))


# A mistake in this file must show up in the test and not look like a host that hangs.
sys.excepthook = lambda kind, error, trace: finish("fuzz.py failed: " + "".join(traceback.format_exception(kind, error, trace))[-600:])
random.seed(7)
while not os.path.exists(os.path.join(folder, "fuzz_now.sig")):
    time.sleep(0.1)
end = time.time() + 6
n = 0
while time.time() < end:
    try:
        s = socket.create_connection(("127.0.0.1", port), 2)
        s.settimeout(0.3)
        kind = n % 6
        if kind == 0: s.sendall(os.urandom(400))
        elif kind == 1: s.sendall(struct.pack("<i", 2**31 - 1) + b"x" * 50)
        elif kind == 2: s.sendall(struct.pack("<i", -5))
        elif kind == 3:  # valid frames with random packets: before the handshake they must be ignored
            for _ in range(60):
                body = bytes([random.randrange(1, 61)]) + os.urandom(random.randrange(0, 60))
                s.sendall(struct.pack("<i", len(body)) + body)
        elif kind == 4: s.sendall(struct.pack("<i", 1000) + b"\x02short")
        else:  # a Hello that is cut off
            body = b"\x02" + struct.pack("<H", 60000) + b"abc"
            s.sendall(struct.pack("<i", len(body)) + body)
        try: s.recv(200)
        except OSError: pass
        s.close()
    except OSError:
        pass
    n += 1
print(n, "hostile connections")


# ---- A guest that knows the password and then talks nonsense ----

def text(value):
    raw = value.encode()
    return struct.pack("<H", len(raw)) + raw


def read(s, size):
    data = b""
    while len(data) < size:
        more = s.recv(size - len(data))
        if not more:
            raise OSError("closed")
        data += more
    return data


def frame(s):
    return read(s, struct.unpack("<i", read(s, 4))[0])


def send(s, body):
    s.sendall(struct.pack("<i", len(body)) + body)


def join():
    s = socket.create_connection(("127.0.0.1", port), 2)
    s.settimeout(3)
    challenge = frame(s)
    while challenge[0] == 255:  # a keep-alive can come first
        challenge = frame(s)
    at = 1 + 8
    at += 2 + struct.unpack_from("<H", challenge, at)[0] + 1  # version, "needs password"
    nonce = challenge[at + 4:at + 4 + struct.unpack_from("<i", challenge, at)[0]]
    proof = hashlib.sha256((nonce.hex() + "secret").encode()).hexdigest()
    send(s, b"\x02" + text("Fuzz") + text("FF0000") + text("f" * 64) + text(proof) + text("fuzz")
         + struct.pack("<H", 1) + text("test.pilot") + text("1") + b"\x01")
    answer = frame(s)
    if answer[0] != 3:  # Welcome
        raise OSError("not accepted: %r" % answer[:60])
    return s


def is_dropped(s, body):
    """Sends the packet until the host answers with a Reject or closes. World changes only count between WorldReady and
    the next world, so WorldReady (0x1a) goes first every time."""
    data, end, again = b"", time.time() + 4, 0
    s.settimeout(0.1)
    while time.time() < end:
        try:
            if time.time() > again:
                send(s, b"\x1a")
                send(s, body)
                again = time.time() + 0.3
            more = s.recv(65536)
            if not more:
                return True
            data += more
        except socket.timeout:
            continue
        except OSError:
            return True
        while len(data) >= 5 and len(data) >= 4 + struct.unpack_from("<i", data)[0]:
            if data[4] == 4:  # Reject
                return True
            data = data[4 + struct.unpack_from("<i", data)[0]:]
    return False


nan, many = struct.pack("<f", float("nan")), struct.pack("<H", 65535)
broken = [
    b"\x0a" + b"\0" * 7,                          # PlayerState, cut off
    b"\x0a" + nan * 3 + b"\0" * 13,                # PlayerState, not a number
    b"\x0d" + b"\0" * 5,                          # Marker, cut off
    b"\x0d" + nan * 3,                             # Marker, not a number
    b"\x1e\x01" + b"\0" * 9,                      # BuildPart, cut off
    b"\x1f\x00" + b"\0" * 16,                     # BuildPlan, without its action number
    b"\x22" + many + b"\0" * 9,                    # Props, impossible count
    b"\x23" + b"\0" * 20,                          # ItemSpawn, cut off
    b"\x23" + b"\0" * 6 + nan * 10 + b"\0" * 4,    # ItemSpawn, not a number
    b"\x24" + b"\0" * 4,                           # ItemRemove, without its action number
    b"\x32" + many + b"\0" * 18,                   # ItemMoves, impossible count
    b"\x32" + struct.pack("<H", 1) + b"\0" * 17 + b"\x01",  # ItemMoves, velocity cut off
    b"\x33" + many + b"\0" * 10,                   # CreatureStates, impossible count
    b"\x33" + struct.pack("<H", 1) + b"\0" * 13 + b"\x02",   # CreatureStates, controller cut off
    b"\x27" + b"\0" * 2,                          # BlueprintUnlock, cut off
    b"\x28" + b"\0" * 2,                          # CreatureRemove, without its action number
    b"\x29" + b"\0" * 3,                          # CreatureHunger, cut off
    b"\x2b" + b"\0" * 10,                         # CreatureCreated, cut off
    b"\x2c" + b"\0" * 3,                          # CreatureMapped, cut off
    b"\x31" + b"\0" * 3,                          # ItemAnimal, cut off
    b"\x0e" + b"\0" * 5,                          # Preview, cut off
    b"\x0f" + b"\0" * 5,                          # Interact, cut off
    b"\x2d" + b"\0" * 9,                          # Cauldron, cut off
    b"\x2d" + b"\0" * 19 + b"\xc8",                # Cauldron, too many ingredients
    b"\x2e\x01" + nan,                            # Well, not a number
    b"\x2f" + b"\0" * 12,                         # Door, cut off
]
dropped, ignored = 0, ""
for body in broken:
    try:
        s = join()
    except OSError as error:
        ignored += " could not join: %s" % error
        break
    if is_dropped(s, body):
        dropped += 1
    else:
        ignored += " " + body[:4].hex()
    s.close()
print(dropped, "of", len(broken), "broken packets got their sender dropped")
time.sleep(1)
finish("%d of %d" % (dropped, len(broken)) + ignored)
