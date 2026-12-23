import base64
import hashlib
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
import zipfile

spec = importlib.util.spec_from_file_location('dependencies', Path(__file__).parents[1] / 'check-runner-dependencies.py')
check = importlib.util.module_from_spec(spec)
spec.loader.exec_module(check)


class PublishedDependencyTests(unittest.TestCase):
    def test_prepared_packages_require_the_exact_private_feed(self):
        lock = {'packages': [], 'publishedPackages': [{'id':'Boutquin.Domain'}],
                'preparedPackages':[{'id':'Boutquin.Storage.Domain'}]}
        config = '<configuration><packageSources><clear/><add key="nuget.org" value="https://api.nuget.org/v3/index.json"/><add key="github" value="https://nuget.pkg.github.com/boutquin/index.json"/></packageSources><packageSourceMapping><packageSource key="nuget.org"><package pattern="Boutquin.Domain"/><package pattern="*"/></packageSource><packageSource key="github"><package pattern="Boutquin.Storage.Domain"/></packageSource></packageSourceMapping></configuration>'
        with tempfile.TemporaryDirectory() as d:
            for name in ('nuget.config', 'nuget.ci.config'):
                (Path(d)/name).write_text(config)
            with patch.object(check, 'ROOT', Path(d)):
                check.verify_mappings(lock)
                p = Path(d)/'nuget.ci.config'
                for old, new in ((check.PRIVATE_FEED, 'wrong-feed'), ('"Boutquin.Storage.Domain"', '"Boutquin.Storage.*"')):
                    p.write_text(config.replace(old, new))
                    with self.subTest(new=new), self.assertRaisesRegex(ValueError, 'exact private feed'):
                        check.verify_mappings(lock)
                p.write_text(config.replace('<clear/>', '<clear/><add key="local" value="folder"/>'))
                with self.assertRaisesRegex(ValueError, 'Only nuget.org'):
                    check.verify_mappings(lock)

    def test_private_feed_archive_is_bound_to_its_locked_bytes(self):
        spec = importlib.util.spec_from_file_location('prepared', Path(__file__).parents[1] / 'prepared-dependencies.py')
        prepared = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(prepared)
        with tempfile.TemporaryDirectory() as d, patch.dict('os.environ', {'BOUTQUIN_PREPARED_FEED':''}):
            path = Path(d)/'package.nupkg'
            path.write_bytes(b'original')
            item = {'id': 'Boutquin.Storage.Domain', 'packageSource': prepared.PRIVATE_FEED, 'sha256': hashlib.sha256(b'original').hexdigest()}
            self.assertEqual(b'original', prepared.verify(item, path))
            path.write_bytes(b'substituted')
            with self.assertRaisesRegex(ValueError, 'archive bytes changed'):
                prepared.verify(item, path)

    def test_rejects_payload_change_even_with_updated_archive_pin(self):
        with tempfile.TemporaryDirectory() as d:
            item, _, archive, _ = self.fixture(Path(d))
            with zipfile.ZipFile(archive) as z:
                item['sealedPayloadSha256'] = {n: hashlib.sha256(z.read(n)).hexdigest() for n in z.namelist()}
            with zipfile.ZipFile(archive, 'a') as z:
                z.writestr('.signature.p7s', b'synthetic-signature-marker')
                z.writestr('unexpected-payload', b'changed')
            item['sha256'] = hashlib.sha256(archive.read_bytes()).hexdigest()
            with self.assertRaisesRegex(ValueError, 'payload differs'):
                check.verify_archive(item, archive)

    def test_rejects_unsigned_form_even_with_exact_payload(self):
        with tempfile.TemporaryDirectory() as d:
            item, _, archive, _ = self.fixture(Path(d))
            with zipfile.ZipFile(archive) as z:
                item['sealedPayloadSha256'] = {n: hashlib.sha256(z.read(n)).hexdigest() for n in z.namelist()}
            with self.assertRaisesRegex(ValueError, 'payload differs'):
                check.verify_archive(item, archive)

    def fixture(self, root):
        item = {'id': 'Boutquin.Storage.Domain', 'version': '2.0.0',
                'sourceRepository': 'https://github.com/boutquin/Boutquin.Storage', 'sourceCommit': 'published'}
        folder = root / item['id'].lower() / item['version']
        folder.mkdir(parents=True)
        archive = folder / 'boutquin.storage.domain.2.0.0.nupkg'
        with zipfile.ZipFile(archive, 'w') as z:
            z.writestr('package.nuspec', '<package><metadata><id>Boutquin.Storage.Domain</id><version>2.0.0</version>'
                       '<repository url="https://github.com/boutquin/Boutquin.Storage" commit="published"/></metadata></package>')
        item['sha256'] = hashlib.sha256(archive.read_bytes()).hexdigest()
        metadata = {'source': 'https://api.nuget.org/v3/index.json',
                    'contentHash': base64.b64encode(hashlib.sha512(archive.read_bytes()).digest()).decode()}
        (folder / '.nupkg.metadata').write_text(json.dumps(metadata))
        (folder / 'boutquin.storage.domain.2.0.0.nupkg.sha512').write_text(metadata['contentHash'])
        return item, folder, archive, metadata

    def test_accepts_exact_published_bytes(self):
        with tempfile.TemporaryDirectory() as d:
            item, folder, _, metadata = self.fixture(Path(d))
            self.assertEqual(folder, check.verify_cached_package(item, Path(d), metadata['source']))

    def test_rejects_old_same_version_archive(self):
        with tempfile.TemporaryDirectory() as d:
            item, folder, archive, metadata = self.fixture(Path(d))
            with zipfile.ZipFile(archive, 'a') as z:
                z.writestr('old-private-candidate.txt', 'same version, different bytes')
            metadata['contentHash'] = base64.b64encode(hashlib.sha512(archive.read_bytes()).digest()).decode()
            (folder / '.nupkg.metadata').write_text(json.dumps(metadata))
            with self.assertRaisesRegex(ValueError, 'SHA-256'):
                check.verify_cached_package(item, Path(d), metadata['source'])

    def test_rejects_private_source_even_for_exact_bytes(self):
        with tempfile.TemporaryDirectory() as d:
            item, folder, _, metadata = self.fixture(Path(d))
            metadata['source'] = str(Path(d) / 'private-feed')
            (folder / '.nupkg.metadata').write_text(json.dumps(metadata))
            with self.assertRaisesRegex(ValueError, 'package source'):
                check.verify_cached_package(item, Path(d), 'https://api.nuget.org/v3/index.json')

    def test_rejects_changed_content_hash(self):
        with tempfile.TemporaryDirectory() as d:
            item, folder, _, metadata = self.fixture(Path(d))
            metadata['contentHash'] = 'old'
            (folder / '.nupkg.metadata').write_text(json.dumps(metadata))
            with self.assertRaisesRegex(ValueError, 'content mismatch'):
                check.verify_cached_package(item, Path(d), metadata['source'])

    def test_signed_content_hash_is_separate_from_archive_hash(self):
        with tempfile.TemporaryDirectory() as d:
            item, folder, _, metadata = self.fixture(Path(d))
            item['contentHash'] = metadata['contentHash'] = 'pinned-signed-content'
            (folder / '.nupkg.metadata').write_text(json.dumps(metadata))
            self.assertEqual(folder, check.verify_cached_package(item, Path(d), metadata['source']))
            (folder / 'boutquin.storage.domain.2.0.0.nupkg.sha512').write_text('wrong-archive-hash')
            with self.assertRaisesRegex(ValueError, 'SHA-512'):
                check.verify_cached_package(item, Path(d), metadata['source'])

    def test_rejects_storage_private_mapping(self):
        root = Path(__file__).resolve().parents[2]
        lock = json.loads((root / 'dependency-source.json').read_text())
        with tempfile.TemporaryDirectory() as d:
            for name in ('nuget.config', 'nuget.ci.config'):
                content = (root / name).read_text().replace('<packageSourceMapping>',
                    '<packageSourceMapping><packageSource key="runner-dependencies"><package pattern="Boutquin.Storage.*" /></packageSource>')
                (Path(d) / name).write_text(content)
            with patch.object(check, 'ROOT', Path(d)), self.assertRaisesRegex(ValueError, 'Private source mapping'):
                check.verify_mappings(lock)


if __name__ == '__main__':
    unittest.main()
