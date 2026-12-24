import unittest
import research_environment_parquet as env


def pin(name, version="1.0", sha="a"):
    return {"name":name, "version":version, "filename":name+"-"+version+"-py3-none-any.whl", "sha256":"sha256:"+sha*64}


class ParquetEnvironmentTests(unittest.TestCase):
    def setUp(self):
        self.base={name:pin(name) for name in ("numpy","pandas","scipy","matplotlib","scikit-learn")}
        self.expanded={**self.base, "pyarrow":pin("pyarrow")}

    def test_exact_prior_pins_retained(self):
        env.validate_expansion(self.base,self.expanded)

    def test_missing_pyarrow(self):
        with self.assertRaises(ValueError):
            env.validate_expansion(self.base,self.base)

    def test_changed_prior_pin(self):
        with self.assertRaises(ValueError):
            env.validate_expansion(self.base,{**self.expanded,"numpy":pin("numpy",sha="b")})

    def test_request_retains_versions(self):
        request=env.request_for({"wheels":list(self.base.values())})
        self.assertEqual(request["requirements"],[name+"==1.0" for name in self.base]+["pyarrow>=15"])


if __name__ == "__main__":
    unittest.main()
