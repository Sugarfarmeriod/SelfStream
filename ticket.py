"""Issue a short-lived, single-use host ticket over the existing SSH connection."""
import hashlib
import hmac
import secrets
import time
from pathlib import Path

def issue():
    key = Path(__file__).with_name('host.key').read_bytes()
    payload = f'host.{int(time.time())}.{secrets.token_hex(16)}'
    print(payload + '.' + hmac.new(key, payload.encode(), hashlib.sha256).hexdigest())

if __name__ == '__main__':
    issue()
