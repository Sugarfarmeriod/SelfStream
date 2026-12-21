"""Initialize a new room in this directory. Never overwrite existing keys."""
import argparse
import datetime as dt
import os
from pathlib import Path
import secrets

def create(path, data):
    with os.fdopen(os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), 'wb') as f:
        f.write(data)

def local_tls():
    from cryptography import x509
    from cryptography.hazmat.primitives import hashes, serialization as ser
    from cryptography.hazmat.primitives.asymmetric import ec
    key = ec.generate_private_key(ec.SECP256R1())
    name = x509.Name([x509.NameAttribute(x509.NameOID.COMMON_NAME, "localhost")])
    now = dt.datetime.now(dt.timezone.utc)
    cert = (x509.CertificateBuilder().subject_name(name).issuer_name(name)
            .serial_number(x509.random_serial_number()).public_key(key.public_key())
            .not_valid_before(now - dt.timedelta(minutes=1))
            .not_valid_after(now + dt.timedelta(days=7))
            .add_extension(x509.SubjectAlternativeName([x509.DNSName("localhost")]), False)
            .sign(key, hashes.SHA256()))
    create("cert/privkey.pem", key.private_bytes(ser.Encoding.PEM, ser.PrivateFormat.PKCS8, ser.NoEncryption()))
    create("cert/fullchain.pem", cert.public_bytes(ser.Encoding.PEM))

if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--local-tls", action="store_true")
    args = parser.parse_args()
    if any(Path(f).exists() for f in ("invite", "host.key", "state/sealed.json")):
        parser.error("Use a fresh directory for a new room")
    for folder in ("cert", "state"):
        Path(folder).mkdir(mode=0o700, exist_ok=True)
    if args.local_tls:
        local_tls()
    create("host.key", secrets.token_bytes(32))
    create("invite", secrets.token_urlsafe(24).encode("ascii"))
