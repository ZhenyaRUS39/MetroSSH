"""Disposable SSH endpoint for the integration test. Only accepts the dummy account on loopback."""
import logging, socket, threading, time
import paramiko

logging.disable(logging.CRITICAL)
key = paramiko.RSAKey.generate(2048)

class Server(paramiko.ServerInterface):
    def __init__(self):
        self.open = threading.Event()
        self.resized = threading.Event()

    def check_auth_password(self, username, password):
        print('AUTH',flush=True)
        if username == "тест" and password == "тестовый-123":
            return paramiko.AUTH_SUCCESSFUL
        return paramiko.AUTH_FAILED

    def get_allowed_auths(self, username):
        return "password"

    def check_channel_request(self, kind, chanid):
        return paramiko.OPEN_SUCCEEDED if kind == "session" else paramiko.OPEN_FAILED_ADMINISTRATIVELY_PROHIBITED

    def check_channel_pty_request(self, channel, term, width, height, *args):
        return term == b"xterm-256color" and width > 0 and height > 0

    def check_channel_shell_request(self, channel):
        self.open.set()
        return True

    def check_channel_window_change_request(self, channel, width, height, *args):
        self.resized.set()
        return True

def serve(sock):
    transport = paramiko.Transport(sock)
    try:
        transport.add_server_key(key)
        server = Server()
        transport.start_server(server=server)
        channel = transport.accept(15)
        if channel is None or not server.open.wait(8):
            return
        channel.sendall("Готово\r\n".encode())
        channel.settimeout(20)
        received = b''
        while not received.endswith(b'\r'):
            part = channel.recv(1000)
            if not part:
                return
            received += part
        channel.sendall(b'echo=' + received + b'\r\n')
        if server.resized.wait(3):
            channel.sendall(b'RESIZED\r\n')
        time.sleep(0.25)
        channel.send_exit_status(0)
        channel.close()
    except (OSError, EOFError, paramiko.SSHException):
        pass
    finally:
        transport.close()

with socket.socket() as sock:
    sock.bind(("127.0.0.1", 0))
    sock.listen()
    print(sock.getsockname()[1],flush=True)
    while True:
        threading.Thread(target=serve,args=(sock.accept()[0],),daemon=True).start()
