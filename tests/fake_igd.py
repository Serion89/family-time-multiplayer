"""A pretend home router on 127.0.0.1 for the UPnP code. Usage: fake_igd.py PORT LOG [ok|taken|elsewhere]

Answers the search on UDP PORT, serves the description and the control URL on TCP PORT and writes
every control request to LOG. "taken" refuses the opening (error 718), "elsewhere" points to another
address than its own, which the game must ignore.
"""
import re, socket, sys, threading

port, log = int(sys.argv[1]), sys.argv[2]
mode = sys.argv[3] if len(sys.argv) > 3 else "ok"
SERVICE = "urn:schemas-upnp-org:service:WANIPConnection:1"
DESCRIPTION = ("<?xml version=\"1.0\"?><root><device><serviceList>"
               "<service><serviceType>urn:schemas-upnp-org:service:Layer3Forwarding:1</serviceType><controlURL>/no</controlURL></service>"
               "<service><serviceType>" + SERVICE + "</serviceType><controlURL>/control</controlURL></service>"
               "</serviceList></device></root>")


def search():
    host = "10.9.8.7" if mode == "elsewhere" else "127.0.0.1"
    while True:
        data, sender = udp.recvfrom(2048)
        if data.startswith(b"M-SEARCH"):
            udp.sendto(("HTTP/1.1 200 OK\r\nLOCATION: http://%s:%d/desc.xml\r\n\r\n" % (host, port)).encode(), sender)


def reply(client, status, body):
    client.sendall(("HTTP/1.0 %s\r\nContent-Type: text/xml\r\nContent-Length: %d\r\n\r\n%s" % (status, len(body), body)).encode())


def serve(client):
    client.settimeout(3)
    data = b""
    while True:
        head, found, body = data.partition(b"\r\n\r\n")
        length = re.search(rb"Content-Length: (\d+)", head)
        if found and len(body) >= (int(length.group(1)) if length else 0):
            break
        more = client.recv(4096)
        if not more:
            return
        data += more
    if head.startswith(b"GET /desc.xml"):
        return reply(client, "200 OK", DESCRIPTION)
    action = re.search(rb"#(\w+)\"", head).group(1).decode()
    with open(log, "a") as f:
        f.write(action + " " + body.decode().replace("\n", " ").replace("\r", "") + "\n")
    if action == "AddPortMapping" and mode == "taken":
        return reply(client, "500 Internal Server Error", "<errorCode>718</errorCode>")
    if action == "GetExternalIPAddress":
        return reply(client, "200 OK", "<NewExternalIPAddress>203.0.113.7</NewExternalIPAddress>")
    reply(client, "200 OK", "")


udp = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
udp.bind(("127.0.0.1", port))
tcp = socket.socket()
tcp.bind(("127.0.0.1", port))
tcp.listen(8)
open(log, "w").close()
threading.Thread(target=search, daemon=True).start()
print("ready", flush=True)
while True:
    client = tcp.accept()[0]
    try:
        serve(client)
    except (OSError, AttributeError):
        pass
    client.close()
