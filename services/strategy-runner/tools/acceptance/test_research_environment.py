import unittest

import research_environment as env


def pin(name, version="1.0", sha="a"):
    return {"name": name, "version": version, "filename": name + "-" + version + "-py3-none-any.whl",
            "sha256": "sha256:" + sha * 64}


class ResearchEnvironmentTests(unittest.TestCase):
    def test_exact_previous_pin_is_kept(self):
        base = {"numpy": pin("numpy")}
        expanded = {**base, "matplotlib": pin("matplotlib"), "scikit-learn": pin("scikit-learn")}
        env.validate_expansion(base, expanded)

    def test_missing_new_package_rejected(self):
        base = {"numpy": pin("numpy")}
        with self.assertRaises(ValueError):
            env.validate_expansion(base, {**base, "matplotlib": pin("matplotlib")})

    def test_replaced_base_wheel_rejected_even_same_version(self):
        base = {"numpy": pin("numpy")}
        expanded = {"numpy": pin("numpy", sha="b"), "matplotlib": pin("matplotlib"),
                    "scikit-learn": pin("scikit-learn")}
        with self.assertRaises(ValueError):
            env.validate_expansion(base, expanded)

    def test_request_keeps_exact_base_versions(self):
        req = env.request_for({"wheels": [pin("numpy", "2.5.5"), pin("pandas", "2.3.3")]})
        self.assertEqual(req["requirements"][:2], ["numpy==2.5.5", "pandas==2.3.3"])
        self.assertIn("matplotlib>=3.9,<4", req["requirements"])
        self.assertIn("scikit-learn>=1.5,<2", req["requirements"])


if __name__ == "__main__":
    unittest.main()
