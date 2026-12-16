"""Trigger one service-scoped deploy. Never log request URLs or secret error bodies."""
import json
import os
import re
import sys
import time
from urllib.error import HTTPError, URLError
from urllib.parse import parse_qs, urlencode, urlsplit, urlunsplit
from urllib.request import HTTPRedirectHandler, Request, build_opener


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def targets(hook, base, sha):
    if not re.fullmatch(r"[a-f0-9]{40}", sha):
        raise ValueError("Invalid Git commit.")
    target = urlsplit(hook)
    params = parse_qs(target.query, strict_parsing=True)
    if (target.scheme != "https" or target.netloc != "api.render.com" or
            not re.fullmatch(r"/deploy/srv-[a-z0-9]+", target.path) or target.fragment or
            set(params) != {"key"} or len(params["key"]) != 1 or not params["key"][0]):
        raise ValueError("Invalid service deploy hook configuration.")
    site = urlsplit(base)
    if (site.scheme != "https" or not re.fullmatch(r"[a-z0-9-]+\.onrender\.com", site.netloc) or
            site.path not in ("", "/") or site.query or site.fragment):
        raise ValueError("Set STAGING_API_URL to the service HTTPS origin.")
    query = urlencode({"key": params["key"][0], "ref": sha})
    return urlunsplit((target.scheme, target.netloc, target.path, query, "")), base.rstrip("/")


def request(url, method):
    req = Request(url, method=method, headers={"Accept": "application/json", "Cache-Control": "no-cache"})
    try:
        with build_opener(NoRedirect).open(req, timeout=15) as res:
            return res.status, res.headers, res.read(8192)
    except HTTPError as exc:
        return exc.code, {}, b""


def serving(status, headers, body, sha):
    if status != 200 or headers.get("X-Focus-Revision") != sha:
        return False
    try:
        return json.loads(body) == {"status": "healthy"}
    except (ValueError, UnicodeError):
        return False


def release(hook, base, sha, http=request, clock=time.monotonic, sleep=time.sleep):
    hook, base = targets(hook, base, sha)
    # POST exactly once: transport failures can leave the trigger outcome unknown.
    code, _, _ = http(hook, "POST")
    if code not in (200, 202):
        raise RuntimeError(f"Render did not accept deploy (HTTP {code}).")
    print(f"Render accepted the deploy (HTTP {code}); waiting for {sha}.", flush=True)
    deadline = clock() + 20 * 60
    while clock() < deadline:
        try:
            if serving(*http(base + "/health", "GET"), sha):
                if http(base + "/auth/me", "GET")[0] == 401:
                    print("Verified running revision, database connectivity and guest auth boundary.")
                    return
        except (OSError, URLError):
            pass  # allow cold start and cutover
        sleep(12)
    raise RuntimeError("Timed out before this exact revision passed smoke checks.")


if __name__ == "__main__":
    try:
        release(os.environ["RENDER_DEPLOY_HOOK"], os.environ["STAGING_API_URL"], os.environ["GITHUB_SHA"])
    except RuntimeError as exc:
        sys.exit(str(exc))
    except (KeyError, ValueError, OSError, URLError):
        sys.exit("Invalid staging configuration or network failure; inspect service events. Do not print the deploy hook.")
