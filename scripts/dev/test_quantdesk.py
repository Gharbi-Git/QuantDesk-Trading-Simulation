import argparse
import importlib.util
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("qd", Path(__file__).with_name("quantdesk.py"))
qd = importlib.util.module_from_spec(spec)
spec.loader.exec_module(qd)

class EnvironmentTests(unittest.TestCase):
    def base(self):
        v = qd.template_values()
        v.update(QD_APP_DB_PASSWORD="app-secret", QD_POSTGRES_ADMIN_PASSWORD="admin-secret",
                 QD_KC_DB_PASSWORD="kc-db", QD_KC_ADMIN_PASSWORD="kc-admin",
                 QD_REGRESSION_DB_PASSWORD="test-secret",
                 Keycloak__ClientSecret="oidc-secret")
        return v

    def test_literal_dotenv_and_windows_paths(self):
        v = qd.parse_env("A='secret#with$dollar'\nB=C:\\QuantDesk\\cache\nC=\n")
        self.assertEqual(v, {"A":"secret#with$dollar","B":r"C:\QuantDesk\cache","C":""})

    def test_duplicate_case_and_expansion_rejected(self):
        for raw in ("A=1\na=2", "A=${SECRET}", "A=\"$SECRET\"", "A=x # comment", "A='a'b'"):
            with self.assertRaises(qd.ConfigError):
                qd.parse_env(raw)

    def test_api_uses_app_not_admin_password(self):
        v = self.base()
        env = qd.api_env(v, {"ConnectionStrings__QuantDesk":"wrong", "MarketData__Enabled":"true"})
        self.assertIn('Password="app-secret"', env["ConnectionStrings__QuantDesk"])
        self.assertNotIn("admin-secret", str(env))
        self.assertEqual(env["MarketData__Enabled"], "false")
        self.assertNotIn("MarketData__AllowedOwnerIds__0", env)

    def test_web_receives_only_public_id(self):
        v = self.base()
        v["VITE_BRANDFETCH_CLIENT_ID"] = "public"
        env = qd.web_env(v, {"Path":"path", "VITE_OTHER_PRIVATE":"bad", "QD_APP_DB_PASSWORD":"bad",
                             "MarketData__SparceroApiKey":"bad", "ConnectionStrings__QuantDesk":"bad"})
        self.assertEqual(env, {"Path":"path", "VITE_BRANDFETCH_CLIENT_ID":"public"})

    def test_compose_only_receives_own_fields(self):
        env = qd.compose_env(self.base(), {})
        self.assertEqual(set(env), set(qd.COMPOSE_KEYS))

    def test_test_database_is_separate(self):
        v = self.base()
        env = qd.test_env(v, {"MarketExplorer__ReferenceSyncEnabled":"true"})
        self.assertIn("Port=55433;Database=quantdesk_test", env["QD_TEST_CONNECTION_STRING"])
        self.assertIn("Port=55433;Database=quantdesk_m03_test", env["ConnectionStrings__QuantDesk"])
        self.assertEqual(env["MarketExplorer__ReferenceSyncEnabled"], "false")
        self.assertNotIn("app-secret", str(env))
        v["QD_REGRESSION_PORT"] = "5433"
        with self.assertRaises(qd.ConfigError):
            qd.test_env(v, {})

    def test_protect_api_database_from_regression(self):
        v = self.base()
        v["QD_PG_PORT"] = "55433"
        with self.assertRaises(qd.ConfigError):
            qd.api_env(v, {})

    def test_preflight_password_passed_via_stdin(self):
        with patch.object(qd, "capture", side_effect=["127.0.0.1:5433", "quantdesk_m03_test|qd_app|t"]) as c, \
             patch.object(qd.socket, "create_connection"):
            qd.db_check("quantdesk-postgres-1", 5433, "quantdesk_m03_test", "private", True)
        args, kwargs = c.call_args
        self.assertNotIn("private", str(args))
        self.assertEqual(kwargs["input_text"], "private\n")

    def test_preflight_wrong_mapping_never_sends_password(self):
        with patch.object(qd, "capture", return_value="127.0.0.1:55433") as c:
            with self.assertRaises(qd.ConfigError):
                qd.db_check("quantdesk-postgres-1", 5433, "quantdesk_m03_test", "private")
        self.assertEqual(c.call_count, 1)

    def test_init_preserves_existing_and_is_idempotent(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            env = root / ".env"
            original = "QD_APP_DB_PASSWORD=dummy-app\nQD_KC_PORT=8180\n"
            env.write_bytes(original.encode("utf-8"))
            args = argparse.Namespace(pilot=False, native=False)
            with patch.object(qd, "ROOT", root), patch.object(qd, "ENV", env), \
                 patch.object(qd, "existing_keycloak", return_value={"Keycloak__ClientSecret":"migrated"}), \
                 patch.object(qd.subprocess, "run") as command:
                command.return_value.returncode = 0
                qd.init(args)
                first = env.read_bytes()
                qd.init(args)
                self.assertEqual(env.read_bytes(), first)
                self.assertTrue(first.startswith(original.encode()))
                self.assertEqual(qd.read_env()["QD_APP_DB_PASSWORD"], "dummy-app")
                self.assertEqual(qd.read_env()["Keycloak__ClientSecret"], "migrated")

    def test_quoted_connection_password(self):
        self.assertTrue(qd.connection("quantdesk", 5433, 'x";y').endswith('Password="x"";y"'))

    def test_reference_sync_migration_is_explicit_and_keeps_password_off_argv(self):
        v = self.base()
        v["QD_APP_DATABASE"] = qd.PILOT
        with patch.object(qd, "db_check") as verify, patch.object(qd, "capture", side_effect=["", "t"]) as cap:
            qd.migrate_reference_sync(v, "regression")
            verify.assert_called_once_with(qd.REGRESSION_CONTAINER, 55433, qd.PILOT, "test-secret", market=True)
            self.assertEqual(cap.call_count, 2)
            args, kwargs = cap.call_args_list[0]
            self.assertNotIn("test-secret", str(args))
            self.assertTrue(kwargs["input_text"].startswith("test-secret\nBEGIN;"))
            self.assertIn("reference_sync_product", kwargs["input_text"])

    def test_reference_sync_migration_rejects_wrong_pilot(self):
        v = self.base()
        v["QD_APP_DATABASE"] = "quantdesk"
        with patch.object(qd, "db_check") as verify, self.assertRaises(qd.ConfigError):
            qd.migrate_reference_sync(v, "pilot")
        verify.assert_not_called()

    def test_unknown_setting_rejected(self):
        v = self.base()
        v["MarketData__Typo"] = "true"
        with self.assertRaises(qd.ConfigError):
            qd.api_env(v, {})

if __name__ == "__main__":
    unittest.main()
