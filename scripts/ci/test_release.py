import unittest
from urllib.parse import parse_qs, urlsplit

from render_staging import release, serving, targets


class ReleaseTest(unittest.TestCase):
    sha = "a" * 40
    base = "https://focus-example.onrender.com"
    hook = "https://api.render.com/deploy/srv-example?key=test-only"

    def test_only_same_service_hook_and_exact_sha(self):
        url, base = targets(self.hook, self.base, self.sha)
        self.assertEqual(base, self.base)
        self.assertEqual(parse_qs(urlsplit(url).query), {"ref": [self.sha], "key": ["test-only"]})
        for bad in (self.hook.replace("https", "http"), self.hook.replace("api.render.com", "api.render.com.example"),
                    self.hook + "&ref=main", self.hook + "&key=other"):
            with self.assertRaises(ValueError):
                targets(bad, base, self.sha)
        with self.assertRaises(ValueError):
            targets(self.hook, base + "/not-origin", self.sha)

    def test_old_or_unhealthy_revision_never_passes(self):
        for status, revision, body in ((503, self.sha, b'{}'), (200, "b" * 40, b'{"status":"healthy"}'),
                                       (200, self.sha, b'{"status":"unhealthy"}'), (200, self.sha, b"<html>")):
            self.assertFalse(serving(status, {"X-Focus-Revision": revision}, body, self.sha))

    def test_queued_then_cutover_requires_health_and_auth(self):
        replies = iter([(202, {}, b""), (200, {}, b'{"status":"healthy"}'),
                        (200, {"X-Focus-Revision": self.sha}, b'{"status":"healthy"}'), (401, {}, b"")])
        calls = []
        def fake(url, method):
            calls.append((url, method))
            return next(replies)
        release(self.hook, self.base, self.sha, fake, lambda: 0, lambda _: None)
        self.assertEqual([method for _, method in calls], ["POST", "GET", "GET", "GET"])
        self.assertEqual(calls[-1][0], self.base + "/auth/me")

    def test_rejected_hook_is_never_retried(self):
        with self.assertRaisesRegex(RuntimeError, "HTTP 401"):
            release(self.hook, self.base, self.sha, lambda *_: (401, {}, b""))
