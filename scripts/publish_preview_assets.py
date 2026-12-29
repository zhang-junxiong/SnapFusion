"""REST transport for the validated preview artifacts from Release-GitHub.ps1."""

import argparse
import hashlib
import json
import os
import re
import ssl
import subprocess
import sys
import time
from dataclasses import dataclass
from pathlib import Path

import requests
from urllib3.exceptions import ConnectTimeoutError, SSLError as UrllibSSLError


REPOSITORY = "zhang-junxiong/SnapFusion-Releases"
API = f"https://api.github.com/repos/{REPOSITORY}"
UPLOADS = f"https://uploads.github.com/repos/{REPOSITORY}/releases"
PUBLIC = f"https://github.com/{REPOSITORY}/releases"


class ReleaseError(Exception):
    pass


class InterruptedTransfer(ReleaseError):
    def __init__(self, message, *, before_send=False, switch_tls=False, read_only=False):
        super().__init__(message)
        self.before_send = before_send
        self.switch_tls = switch_tls
        self.read_only = read_only


@dataclass(frozen=True)
class Asset:
    path: Path
    size: int
    digest: str
    media_type: str


def local_assets(version, zip_path, installer_path, deltas=()):
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+-ux\.[0-9]+", version):
        raise ReleaseError("Expected a preview version such as 1.0.2-ux.9.")
    assets = {}
    prefix = f"SnapFusion-{version}-win-x64"
    packages = [(zip_path, ".zip", "application/zip"),
                (installer_path, "-setup.exe", "application/octet-stream")]
    for delta in deltas:
        if not re.fullmatch(re.escape(prefix) + r"\.from-\d+\.\d+\.\d+(?:-[0-9a-zA-Z.-]+)?\.sfd", delta.name):
            raise ReleaseError("Unexpected update delta name.")
        packages.append((delta, delta.name[len(prefix):], "application/octet-stream"))
    for path, suffix, media_type in packages:
        if path.name in assets:
            raise ReleaseError("Duplicate release asset.")
        if suffix.endswith(".sfd"):
            with path.open("rb") as stream:
                if stream.read(4) != b"SFD1":
                    raise ReleaseError("Invalid delta header.")
                size = int.from_bytes(stream.read(4), "little")
                if not 0 < size <= 4194304:
                    raise ReleaseError("Invalid delta manifest size.")
                try:
                    manifest = json.loads(stream.read(size))
                except ValueError as exc:
                    raise ReleaseError("Invalid delta manifest.") from exc
            target = assets[zip_path.name]
            if (not isinstance(manifest, dict) or manifest.get("To") != version
                    or manifest.get("From") != suffix[6:-4]
                    or str(manifest.get("ZipHash")).lower() != target.digest
                    or manifest.get("ZipLength") != target.size or path.stat().st_size >= target.size):
                raise ReleaseError("Delta does not match the full package.")
        if path.name != prefix + suffix or not path.is_file():
            raise ReleaseError(f"Expected the file {prefix}{suffix}.")
        with path.open("rb") as data:
            digest = hashlib.file_digest(data, "sha256").hexdigest()
        size = path.stat().st_size
        if size <= 0:
            raise ReleaseError(f"Empty artifact: {path.name}")
        assets[path.name] = Asset(path, size, digest, media_type)
        sidecar = path.with_name(path.name + ".sha256")
        contents = sidecar.read_bytes()
        if contents.decode("utf-8-sig").rstrip("\r\n") != f"{digest}  {path.name}":
            raise ReleaseError(f"Checksum does not match: {sidecar.name}")
        assets[sidecar.name] = Asset(
            sidecar, len(contents), hashlib.sha256(contents).hexdigest(), "text/plain"
        )
    return assets


def read_token():
    try:
        import win32cred
        import pywintypes
    except ImportError:
        raise ReleaseError("Windows release publishing requires pywin32.") from None
    try:
        record = win32cred.CredRead("SnapFusion-GitHub-Release", win32cred.CRED_TYPE_GENERIC)
    except pywintypes.error as exc:
        raise ReleaseError(
            f"Cannot read the SnapFusion-GitHub-Release credential (Windows error {exc.winerror})."
        ) from None
    token = record.get("CredentialBlob")
    if isinstance(token, bytes):
        try:
            token = token.decode("utf-16-le" if b"\x00" in token else "ascii")
        except UnicodeError:
            token = None
    if isinstance(token, str):
        token = token.rstrip("\x00")
    if not isinstance(token, str) or not re.fullmatch(r"[a-zA-Z0-9._~+/=-]+", token):
        raise ReleaseError("The SnapFusion-GitHub-Release credential has an invalid token format.")
    return token


class WindowsHttpsAdapter(requests.adapters.HTTPAdapter):
    """Use the Windows system curl (Schannel) with the prepared GitHub request."""

    def __init__(self, curl_path):
        super().__init__()
        self.curl_path = str(curl_path)
        self.use_system_curl = True

    def use_verified_python_https(self):
        if self.use_system_curl:
            self.use_system_curl = False
            print("Switching this session to Python HTTPS with certificate verification.", flush=True)

    def send(self, request, stream=False, timeout=None, verify=True, cert=None, proxies=None):
        if not verify or cert:
            raise ReleaseError("Expected verified HTTPS without a client certificate.")
        if not self.use_system_curl:
            return super().send(request, stream=stream, timeout=timeout, verify=verify, proxies=proxies)
        config = []

        def option(name, value):
            if re.search(r"[\x00-\x1f\x7f]", value):
                raise ReleaseError("Invalid control character in a transfer option.")
            escaped = value.replace("\\", "\\\\").replace('"', '\\"')
            config.append(f'{name} = "{escaped}"')

        option("url", request.url)
        option("request", request.method)
        proxy = requests.utils.select_proxy(request.url, proxies or {})
        # Requests already evaluated Windows proxy settings and bypass rules for this URL.
        option("proxy", proxy or "")
        if proxy:
            option("noproxy", "")
        if isinstance(verify, str):
            option("capath" if Path(verify).is_dir() else "cacert", verify)
        for name in ("Accept", "User-Agent", "X-GitHub-Api-Version", "Cache-Control",
                     "Authorization", "Content-Type"):
            if name in request.headers:
                option("header", f"{name}: {request.headers[name]}")

        upload = hasattr(request.body, "read")
        if upload:
            # curl streams directly from disk. POST selects GitHub's upload method.
            option("upload-file", str(Path(request.body.name).resolve(strict=True)))
        elif request.body is not None:
            option("data-raw", request.body.decode("utf-8"))

        # Keep the body and status on stdout. Only curl's final counter record can prove
        # that this attempt sent neither HTTP headers nor upload bytes.
        write_out = (r"\n%{http_code}%{stderr}\nSNAPFUSION_TRANSFER:"
                     r"%{size_request}:%{size_upload}:%{http_code}\n")
        args = [self.curl_path, "--disable", "--config", "-", "--globoff", "--proto", "=https",
                "--silent", "--show-error", "--connect-timeout", "15",
                "--max-time", "1800" if upload else "240", "--write-out", write_out]
        payload = ("\n".join(config) + "\n").encode("utf-8")
        for attempt in range(3):
            result = subprocess.run(args, input=payload, capture_output=True, check=False)
            if result.returncode == 0:
                break
            code = result.returncode
            endpoint = request.url.partition("?")[0]
            trailer = re.search(rb"\nSNAPFUSION_TRANSFER:(\d+):(\d+):(\d{3})\r?\n\Z", result.stderr)
            status = result.stdout.rpartition(b"\n")[2]
            certificate_failure = (code in (51, 58, 60, 77, 82, 83, 90, 91)
                                   or certificate_diagnostic(result.stderr.lower()))
            if not certificate_failure:
                for reported in (status, trailer[3] if trailer else b""):
                    if re.fullmatch(rb"[34][0-9]{2}", reported):
                        raise http_error(request.method, endpoint, int(reported))
            handshake = code == 35 and not certificate_failure
            reason = {
                5: "proxy name resolution failed", 6: "host name resolution failed",
                7: "connection refused or blocked", 26: "could not read the local upload",
                28: "connection or transfer timed out", 35: "TLS handshake failed",
                52: "connection closed without an HTTP response", 55: "connection failed while sending",
                56: "connection failed while receiving", 60: "certificate verification failed",
                77: "could not read the configured CA bundle", 97: "proxy handshake failed",
            }.get(code, "transfer failed")
            if certificate_failure and code != 77:
                reason = "certificate verification failed"
            # Raw stderr can contain proxy credentials and authenticated request details.
            detail = f"Windows HTTPS: {reason} (curl {code})"
            message = f"GitHub {request.method} {endpoint} failed. {detail}."
            if certificate_failure or code not in (5, 6, 7, 16, 18, 28, 35, 52, 55, 56, 92):
                raise ReleaseError(message)
            if request.method != "GET":
                before_send = (code in (5, 6, 7, 28, 35) and trailer is not None
                               and trailer.groups() == (b"0", b"0", b"000"))
                raise InterruptedTransfer(message, before_send=before_send, switch_tls=handshake)
            if handshake and (b"SEC_E_NO_CREDENTIALS" in result.stderr or attempt == 2):
                self.use_verified_python_https()
                return super().send(request, stream=stream, timeout=timeout, verify=verify, proxies=proxies)
            if attempt == 2:
                raise ReleaseError(message)
            print(f"{detail}. Retrying GET ({attempt + 2}/3).", flush=True)
            time.sleep(2 ** attempt)

        body, separator, status = result.stdout.rpartition(b"\n")
        if not separator or not re.fullmatch(rb"[1-5][0-9]{2}", status):
            error_type = ReleaseError if request.method == "GET" else InterruptedTransfer
            raise error_type("Windows HTTPS returned an invalid HTTP status.")
        response = requests.Response()
        response.status_code = int(status)
        response.request = request
        response.url = request.url
        response._content = body
        response._content_consumed = True
        return response


def session(token=None):
    client = requests.Session()
    if sys.platform == "win32":
        system_curl = Path(os.environ["SystemRoot"]) / "System32" / "curl.exe"
        if system_curl.is_file():
            client.mount("https://", WindowsHttpsAdapter(system_curl))
    client.headers.update({
        "Accept": "application/vnd.github+json",
        "User-Agent": "SnapFusion-Release-Publisher",
        "X-GitHub-Api-Version": "2022-11-28",
        "Cache-Control": "no-cache",
    })

    # Using explicit auth prevents requests from substituting credentials from .netrc.
    def authenticate(request):
        request.headers.pop("Cookie", None)
        if token:
            request.headers["Authorization"] = "Bearer " + token
        else:
            request.headers.pop("Authorization", None)
        return request

    client.auth = authenticate
    return client


def certificate_diagnostic(diagnostic):
    # Schannel can report a certificate error as a TLS handshake failure (curl 35).
    return re.search(
        rb"certificate|cert_e_|crypt_e_|cert_trust_|sec_e_cert|untrusted|wrong_principal|"
        rb"unknown[ _]ca|bad[ _]cert|self[-_ ]signed|revoc|hostname mismatch|"
        rb"0x800b01[0-9a-f]{2}|0x800903(?:22|25|27|28)", diagnostic) is not None


def http_error(method, endpoint, code):
    message = f"GitHub {method} {endpoint} returned HTTP {code}."
    if method != "GET" and code in (409, 422):
        return InterruptedTransfer(message, read_only=True)
    if code in (502, 503, 504):
        return InterruptedTransfer(message)
    return ReleaseError(message)


def python_transfer_error(method, endpoint, exc):
    # Requests and urllib3 wrap errors. Follow the chain to distinguish a failure
    # opening a connection from one that may have happened after a write.
    pending = [exc]
    chain = []
    seen = set()
    while pending:
        error = pending.pop()
        if not isinstance(error, BaseException) or id(error) in seen:
            continue
        seen.add(id(error))
        chain.append(error)
        # An implicit __context__ can belong to an earlier operation being recovered.
        pending.extend((*error.args, error.__cause__, getattr(error, "reason", None),
                        getattr(error, "original_error", None)))

    reason = type(exc).__name__
    certificate = next((error for error in chain if isinstance(error, ssl.SSLCertVerificationError)), None)
    if certificate is not None:
        reason = "certificate verification failed"
        if isinstance(getattr(certificate, "verify_code", None), int):
            reason += f", verify code {certificate.verify_code}"
    # Never log raw exception strings. Some libraries only retain textual TLS errors.
    tls = any(isinstance(error, (ssl.SSLError, requests.exceptions.SSLError, UrllibSSLError))
              for error in chain)
    transient_eof = any(isinstance(error, ssl.SSLEOFError) for error in chain)
    certificate_failure = certificate is not None
    for error in chain:
        diagnostic = str(error).lower().encode("utf-8", errors="replace")
        certificate_failure |= certificate_diagnostic(diagnostic)
        if tls:
            transient_eof |= b"unexpected_eof" in diagnostic or b"eof occurred" in diagnostic
    if certificate_failure and certificate is None:
        reason = "certificate verification failed"
    message = f"GitHub {method} {endpoint} failed ({reason})."
    if certificate_failure or (tls and not transient_eof):
        return ReleaseError(message)
    if isinstance(exc, (requests.ConnectionError, requests.Timeout, requests.exceptions.ChunkedEncodingError)):
        before_send = any(isinstance(error, (requests.ConnectTimeout, ConnectTimeoutError)) for error in chain)
        return InterruptedTransfer(message, before_send=before_send)
    return ReleaseError(message)


def request(client, method, url, status, **kwargs):
    # All endpoints are constructed locally. Do not follow server-provided URLs or redirects.
    if not (url == API or url.startswith(API + "/") or url.startswith(UPLOADS + "/")):
        raise ReleaseError("Unexpected GitHub endpoint.")
    endpoint = url.partition("?")[0]
    for attempt in range(3):
        if method == "GET":
            kwargs.setdefault("params", {})["_"] = str(time.time_ns())
        try:
            with client.request(method, url, allow_redirects=False, timeout=(15, 240), **kwargs) as response:
                if response.status_code != status:
                    failure = http_error(method, endpoint, response.status_code)
                else:
                    try:
                        return response.json()
                    except requests.exceptions.JSONDecodeError:
                        error_type = ReleaseError if method == "GET" else InterruptedTransfer
                        raise error_type(f"GitHub {method} {endpoint} returned invalid JSON.") from None
        except requests.RequestException as exc:
            failure = python_transfer_error(method, endpoint, exc)
        if method != "GET" or not isinstance(failure, InterruptedTransfer):
            raise failure from None
        if attempt == 2:
            raise ReleaseError(str(failure)) from None
        print(f"{failure} Retrying GET ({attempt + 2}/3).", flush=True)
        time.sleep(2 ** attempt)


def entries(value):
    if not isinstance(value, list) or not all(isinstance(item, dict) for item in value):
        raise ReleaseError("GitHub returned an invalid release or asset list.")
    return value


def find_release(client, tag):
    match = None
    page = 1
    while True:
        releases = entries(request(client, "GET", API + "/releases", 200,
                                   params={"per_page": 100, "page": page}))
        for release in releases:
            if release.get("tag_name") == tag:
                if match is not None:
                    raise ReleaseError(f"Several releases have tag {tag}. Inspect them before retrying.")
                match = release
        if len(releases) < 100:
            return match
        page += 1


def check_release(release, metadata):
    if not isinstance(release, dict) or type(release.get("id")) is not int or release["id"] <= 0:
        raise ReleaseError("GitHub returned an invalid release ID.")
    if type(release.get("draft")) is not bool or release.get("prerelease") is not True:
        raise ReleaseError("Expected a release marked as a preview.")
    for key in ("tag_name", "name", "body"):
        value = release.get(key)
        if key == "body" and isinstance(value, str):
            value = value.replace("\r\n", "\n")
        if value != metadata[key]:
            raise ReleaseError(f"The remote release {key} differs from the requested preview.")
    return release["id"]


def check_assets(remote, assets, *, public_tag=None):
    present = set()
    for entry in entries(remote):
        name = entry.get("name")
        if not isinstance(name, str) or name not in assets or name in present:
            raise ReleaseError("The release contains an unexpected or duplicate asset. Inspect the release.")
        local = assets[name]
        if (entry.get("state") != "uploaded" or type(entry.get("size")) is not int
                or entry["size"] != local.size or entry.get("digest") != "sha256:" + local.digest):
            raise ReleaseError(f"Remote state, size or SHA-256 differs for {name}. Inspect the release.")
        if public_tag and entry.get("browser_download_url") != f"{PUBLIC}/download/{public_tag}/{name}":
            raise ReleaseError(f"Unexpected public download URL for {name}.")
        present.add(name)
    return present


def verify_public(client, metadata, release_id, assets):
    tag = metadata["tag_name"]
    # Match the desktop updater's feed and page size. A unique cache key prevents stale success.
    for delay in (0, 2, 4, 8, 16):
        if delay:
            time.sleep(delay)
        releases = entries(request(client, "GET", API + "/releases", 200, params={"per_page": 30}))
        matches = [item for item in releases if item.get("tag_name") == tag]
        if not matches:
            continue
        if len(matches) != 1 or check_release(matches[0], metadata) != release_id or matches[0]["draft"]:
            raise ReleaseError("Unexpected release identity or visibility in the anonymous update feed.")
        present = check_assets(matches[0].get("assets"), assets, public_tag=tag)
        if present == assets.keys():
            return
    raise ReleaseError(f"The anonymous update feed has not yet confirmed {tag} with all expected assets.")


def write_with_recovery(writer, label, write, lookup, *, repeat_if_sent):
    # Retrying a write starts with checking what GitHub already did. Only a GET
    # can be retried inside the transport layer.
    for attempt in range(1, 6):
        try:
            return write()
        except InterruptedTransfer as failure:
            print(f"{label}: {failure} Checking GitHub before any further write.", flush=True)
            # The state read also opens the verified pooled connection before a retry.
            if failure.switch_tls and attempt >= 2:
                adapter = writer.get_adapter(API)
                if isinstance(adapter, WindowsHttpsAdapter):
                    adapter.use_verified_python_https()
            delays = (min(2 ** (attempt - 1), 8),) if failure.before_send else (1, 2, 4, 8)
            for delay in delays:
                time.sleep(delay)
                recovered = lookup()
                if recovered is not None:
                    print(f"{label}: confirmed on GitHub.", flush=True)
                    return recovered
            if failure.read_only or (not failure.before_send and not repeat_if_sent):
                raise ReleaseError(f"{label}: GitHub has not confirmed the result. "
                                   f"No second write was sent. Last error: {failure}") from None
            if attempt == 5:
                raise ReleaseError(f"{label}: five attempts exhausted. Last error: {failure}") from None
            print(f"{label}: retrying ({attempt + 1}/5).", flush=True)


def get_or_create_preview(writer, metadata):
    tag = metadata["tag_name"]

    def lookup():
        release = find_release(writer, tag)
        if release is not None:
            check_release(release, metadata)
        return release

    existing = lookup()
    if existing is not None:
        return existing

    def create():
        release = request(writer, "POST", API + "/releases", 201,
                          json={**metadata, "draft": True, "make_latest": "false"})
        if not isinstance(release, dict) or release.get("draft") is not True:
            raise ReleaseError("GitHub did not confirm creation of a draft.")
        return release

    # A lost create response followed by an empty list is insufficient evidence
    # to create another draft. A confirmed pre-send failure can be repeated.
    return write_with_recovery(writer, "Create draft " + tag, create, lookup, repeat_if_sent=False)


def complete_preview(writer, metadata, assets):
    release = get_or_create_preview(writer, metadata)
    release_id = check_release(release, metadata)
    endpoint = f"{API}/releases/{release_id}"

    def snapshot():
        current = request(writer, "GET", endpoint, 200)
        if check_release(current, metadata) != release_id:
            raise ReleaseError("The remote release ID changed.")
        return current

    def upload(asset):
        name = asset.path.name

        def send_file():
            # Each attempt starts a new stream at offset zero.
            with asset.path.open("rb") as data:
                return request(writer, "POST", f"{UPLOADS}/{release_id}/assets", 201,
                               params={"name": name}, headers={"Content-Type": asset.media_type},
                               data=data)

        def lookup_asset():
            current = snapshot()
            remote = current.get("assets")
            present = check_assets(remote, assets)
            if not current["draft"] and present != assets.keys():
                raise ReleaseError("The public preview is missing verified assets.")
            return next((item for item in remote if item["name"] == name), None)

        print(f"Uploading {name} ({asset.size} bytes)", flush=True)
        uploaded = write_with_recovery(writer, "Upload " + name, send_file, lookup_asset,
                                       repeat_if_sent=True)
        if check_assets([uploaded], assets) != {name}:
            raise ReleaseError(f"GitHub returned an unexpected asset after uploading {name}.")

    if release["draft"]:
        remote = request(writer, "GET", endpoint + "/assets", 200, params={"per_page": 100})
        present = check_assets(remote, assets)
        for name, asset in assets.items():
            if name not in present:
                upload(asset)
        release = snapshot()

    def require_all_assets(current):
        if check_assets(current.get("assets"), assets) != assets.keys():
            raise ReleaseError("The release must contain all verified assets before publication.")

    require_all_assets(release)
    if release["draft"]:
        def make_public():
            return request(writer, "PATCH", endpoint, 200, json={"draft": False, "make_latest": "false"})

        def lookup_public():
            current = snapshot()
            require_all_assets(current)
            return None if current["draft"] else current

        release = write_with_recovery(writer, "Publish " + metadata["tag_name"], make_public,
                                      lookup_public, repeat_if_sent=True)
        if check_release(release, metadata) != release_id or release["draft"]:
            raise ReleaseError("GitHub did not confirm publication of the preview.")
    return release_id


def publish(version, notes_path, zip_path, installer_path, *, zip_sha256=None, installer_sha256=None, deltas=()):
    assets = local_assets(version, zip_path, installer_path, deltas)
    if (zip_sha256 is None) != (installer_sha256 is None):
        raise ReleaseError("Provide both validated artifact hashes together.")
    if zip_sha256 is not None:
        for path, expected in ((zip_path, zip_sha256), (installer_path, installer_sha256)):
            if assets[path.name].digest != expected.lower():
                raise ReleaseError(f"{path.name} differs from the preview build that was verified.")
    notes = notes_path.read_text(encoding="utf-8-sig")
    if not notes.strip():
        raise ReleaseError("Preview release notes are empty.")
    tag = "v" + version
    metadata = {"tag_name": tag, "name": "SnapFusion " + version, "body": notes, "prerelease": True}
    with session() as public:
        repo = request(public, "GET", API, 200)
        if (not isinstance(repo, dict) or repo.get("full_name") != REPOSITORY
                or repo.get("private") is not False or repo.get("visibility") != "public"
                or not isinstance(repo.get("owner"), dict) or repo["owner"].get("type") != "User"):
            raise ReleaseError(f"Expected the public personal repository {REPOSITORY}.")
        with session(read_token()) as writer:
            release_id = complete_preview(writer, metadata, assets)
        verify_public(public, metadata, release_id, assets)
    print(f"Verified public preview and all {len(assets)} asset digests: {PUBLIC}/tag/{tag}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--version", required=True)
    parser.add_argument("--notes", required=True, type=Path)
    parser.add_argument("--zip", required=True, type=Path)
    parser.add_argument("--installer", required=True, type=Path)
    parser.add_argument("--delta", type=Path, action="append", default=[])
    parser.add_argument("--zip-sha256", help="SHA-256 of the previously verified ZIP")
    parser.add_argument("--installer-sha256", help="SHA-256 of the previously verified installer")
    args = parser.parse_args()
    try:
        publish(args.version, args.notes, args.zip, args.installer,
                zip_sha256=args.zip_sha256, installer_sha256=args.installer_sha256, deltas=args.delta)
    except (ReleaseError, OSError, UnicodeError) as exc:
        print(f"Release check failed: {exc}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
