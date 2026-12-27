"""Connects to the test host with garbage, half-open and oversized traffic. The host must keep running."""
import os, random, socket, struct, sys, time

port, folder = int(sys.argv[1]), sys.argv[2]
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
open(os.path.join(folder, "fuzz_done.sig"), "w").close()
