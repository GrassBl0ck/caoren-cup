const fs = require('node:fs');
const path = require('node:path');
const { Arch, Platform, build } = require('electron-builder');

const projectDir = path.resolve(__dirname, '..');
const gallery = path.resolve(process.env.CAOREN_IMAGE_BUNDLE || path.join(projectDir, 'dist/image-bundle'));

async function configureWizard(projectFile) {
  const xml = await fs.promises.readFile(projectFile, 'utf8');
  // The stock wizard skips the folder page for a current-user install.
  const skipFolder = 'Value="VerifyReadyDlg" Order="6">WixAppFolder = "WixPerUserFolder"';
  if (!xml.includes(skipFolder)) throw new Error('WiX 安装向导模板已改变，请重新检查目录选择页。');
  const localized = xml.replace(skipFolder, skipFolder.replace('VerifyReadyDlg', 'InstallDirDlg'))
    .replace('Language="1033"', 'Language="2052"');
  await fs.promises.writeFile(projectFile, localized, 'utf8');
}

function galleryFiles() {
  const index = JSON.parse(fs.readFileSync(path.join(gallery, 'index.json'), 'utf8'));
  const size = fs.statSync(path.join(gallery, 'images.pack')).size;
  if (!size || size !== index.size || !Object.keys(index.images || {}).length) {
    throw new Error('图库不完整，请先生成完整包，或用 CAOREN_IMAGE_BUNDLE 指向已有 image-bundle 目录。');
  }
  return [{ from: gallery, to: 'image-bundle', filter: ['images.pack', 'index.json'] }];
}

async function main() {
  const args = process.argv.slice(2);
  const lightweight = args[0] === '--lightweight';
  const managed = lightweight && args.length === 3 && args[1] === '--distribution';
  if (args.length && !managed && !(args.length === 1 && lightweight)) {
    throw new Error('用法：node scripts/build-installer.js [--lightweight [--distribution 文件]]');
  }
  // Only a dedicated managed build can embed its site and verification key.
  const distribution = managed && require('../src/client-config').distributionSettings(
    JSON.parse(fs.readFileSync(args[2], 'utf8'))
  );
  const directory = managed ? 'installer-managed' : lightweight ? 'installer-lightweight' : 'installer';
  await build({
    projectDir,
    targets: Platform.WINDOWS.createTarget(['msi'], Arch.x64),
    config: {
      directories: { output: path.join(projectDir, 'dist', directory) },
      ...(managed && { extraMetadata: { managedDistribution: distribution } }),
      electronDist: path.join(path.dirname(require.resolve('electron/package.json')), 'dist'),
      extraFiles: [
        ...(lightweight ? [] : galleryFiles()),
        ...(managed ? [] : [{ from: path.join(projectDir, 'SERVER-SETUP.md'), to: 'SERVER-SETUP.md' }]),
      ],
      msi: {
        artifactName: '草台杯客户端-安装程序-v${version}.${ext}',
        oneClick: false,
        runAfterFinish: false,
        additionalLightArgs: ['-cultures:zh-cn'],
      },
      msiProjectCreated: configureWizard,
    },
  });
}

main().catch(error => { console.error(error); process.exitCode = 1; });

