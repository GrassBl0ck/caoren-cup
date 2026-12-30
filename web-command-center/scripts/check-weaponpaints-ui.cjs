const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');

const root = path.resolve(__dirname, '..');
const html = fs.readFileSync(path.join(root, 'pages', 'cs.html'), 'utf8');
const js = fs.readFileSync(path.join(root, 'public', 'js', 'weaponpaints-app.js'), 'utf8');
const lobbyJs = fs.readFileSync(path.join(root, 'public', 'js', 'lobby-app.js'), 'utf8');
const css = fs.readFileSync(path.join(root, 'public', 'css', 'weaponpaints.css'), 'utf8');
const webPackageScript = fs.readFileSync(path.join(root, '..', 'scripts', 'package-caoren-web.ps1'), 'utf8');
const webPackageCommon = fs.readFileSync(path.join(root, '..', 'scripts', 'CaorenRelease.psm1'), 'utf8');
const socketApi = fs.readFileSync(path.join(root, 'src', 'weaponpaints', 'socket-api.ts'), 'utf8');
const service = fs.readFileSync(path.join(root, 'src', 'weaponpaints', 'service.ts'), 'utf8');
const repository = fs.readFileSync(path.join(root, 'src', 'weaponpaints', 'repository.ts'), 'utf8');
const mysqlRepository = fs.readFileSync(path.join(root, 'src', 'weaponpaints', 'mysql-repository.ts'), 'utf8');

assert.match(html, /id="weaponpaints-open-btn"/);
assert.match(html, /id="weaponpaints-panel"/);
assert.match(
    html,
    /id="weaponpaints-open-btn"[^>]*class="[^"]*weaponpaints-promo[^"]*"[^>]*aria-label="打开换肤中心"/,
    '大厅换肤入口必须升级为可访问的右侧宣传卡片',
);
assert.match(html, /class="weaponpaints-promo-slides"/, '宣传卡片必须提供高级皮肤轮播区域');
assert.ok(
    (html.match(/class="weaponpaints-promo-slide"/g) || []).length >= 4,
    '宣传卡片至少轮播四张精选高级皮肤',
);
assert.match(html, />换肤中心</, '宣传卡片必须固定显示“换肤中心”');
assert.doesNotMatch(html, /weaponpaints-promo-name/, '宣传卡片下方不应显示当前皮肤名称');
assert.match(
    html,
    /src="\/weaponpaints\/base\/images\/weapon_knife_butterfly-[0-9]+\.png"/,
    '宣传卡片应复用本地蝴蝶刀图片',
);
for (const featuredImage of ['weapon_awp-344.png', 'weapon_ak47-180.png', 'weapon_m4a1-309.png', 'weapon_knife_karambit-415.png']) {
    assert.match(html, new RegExp(`/weaponpaints/base/images/${featuredImage.replace('.', '\\.')}"`), `宣传卡片缺少精选皮肤 ${featuredImage}`);
}
const identityToolbarStart = html.indexOf('<div class="identity-toolbar-actions">');
const identityToolbarEnd = html.indexOf('</div>', identityToolbarStart);
assert.ok(identityToolbarStart >= 0 && identityToolbarEnd > identityToolbarStart, '必须能定位大厅工具栏操作区');
assert.doesNotMatch(
    html.slice(identityToolbarStart, identityToolbarEnd),
    /id="weaponpaints-open-btn"/,
    '旧的“我的换肤”工具栏按钮必须删除',
);
const lobbyAreaStart = html.indexOf('<div id="lobby-area"');
const postLobbyMarker = html.indexOf('<!-- 须知模态框 -->', lobbyAreaStart);
assert.ok(lobbyAreaStart >= 0 && postLobbyMarker > lobbyAreaStart, '必须能定位大厅容器边界');
assert.doesNotMatch(
    html.slice(lobbyAreaStart, postLobbyMarker),
    /id="weaponpaints-panel"/,
    '换肤面板必须位于隐藏大厅容器之外，确保未参赛玩家也能打开',
);
assert.doesNotMatch(
    html.slice(lobbyAreaStart, postLobbyMarker),
    /id="weaponpaints-open-btn"/,
    '换肤入口不能放在默认隐藏的大厅容器内，否则账号已登录但未参赛时入口仍不可见',
);
const loginAreaStart = html.indexOf('<div id="login-area">');
const promoIndex = html.indexOf('id="weaponpaints-open-btn"');
assert.ok(loginAreaStart >= 0, '必须能定位账号中心容器');
assert.ok(
    promoIndex > loginAreaStart && promoIndex < lobbyAreaStart,
    '换肤入口必须位于账号中心之后、大厅容器之前的公共层级',
);
assert.match(
    html,
    /id="weaponpaints-open-btn"[^>]*hidden/,
    '换肤入口必须默认隐藏，只在账号会话或管理员会话有效时显示',
);
assert.match(html, /weaponpaints-app\.js/);
assert.match(html, /weaponpaints-entry\.js/);
assert.match(html, /weaponpaints\.css/);
assert.match(html, /weaponpaints\.css\?v=skin-groups-2/);
assert.match(html, /weaponpaints-entry\.js\?v=1\.11\.1-pcskin1/);
assert.match(html, /weaponpaints-app\.js\?v=skin-groups-2/);
assert.match(html, /class="weaponpaints-group-help"[\s\S]*?皮肤组是什么？[\s\S]*?CT 和 T/);
assert.match(js, /function changeSkinGroup[\s\S]*?guardUnsavedChange\([\s\S]*?expectedGroup/);
assert.match(js, /await loadTarget\(result\?\.id \?\? payload\.groupId\)/, '新建和改名后保留所选组，不能误切换正在使用的搭配');
assert.ok(
    html.indexOf('/js/weaponpaints-entry.js') < html.indexOf('/js/weaponpaints-app.js'),
    '入口显隐模块必须先于换肤面板脚本加载',
);
for (const category of ['gun', 'knife', 'glove', 'agent', 'music', 'pin', 'keychain']) {
    assert.match(js, new RegExp(`['"]${category}['"]`), `缺少分类 ${category}`);
}
assert.match(js, /id:\s*['"]sticker['"][^\n]*showInNav:\s*false/, '印花不应作为顶部独立分类');
assert.match(js, /id:\s*['"]keychain['"][^\n]*showInNav:\s*false/, '挂件不应作为顶部独立分类');
assert.match(js, /selectedCosmeticKey/, '单选装备必须保留待保存状态');
assert.match(js, /当前使用/, '右侧必须显示数据库中当前使用的单选装备');
assert.match(js, /待保存/, '右侧必须区分尚未保存的预览');
assert.match(js, /wp-save-cosmetic/, '探员、音乐盒和徽章必须通过明确的保存按钮生效');
assert.match(js, /weaponpaints-card-status/, '目录卡片必须显示当前使用或待保存状态');
assert.match(js, /currentSelectionItem/, '当前使用卡片必须按已保存涂装解析，不能被待保存预览覆盖');
assert.match(js, /finishItemStatus/, '涂装弹层必须区分当前使用和待保存涂装');
assert.match(js, /WEAPONPAINTS_ACTION/);
assert.match(js, /state\.status\?\.isAdmin[\s\S]*targetSteamId/, '仅管理员代管请求可携带目标 SteamID');
assert.doesNotMatch(js, /selfSteamId/, '普通玩家不应从服务端接收或编辑 SteamID');
assert.doesNotMatch(html, /weaponpaints-copy-btn/, '阵营配置覆盖按钮应完全移除');
assert.doesNotMatch(js, /copyTeam|action:\s*['"]copyTeam['"]/, '前端阵营配置覆盖逻辑应完全移除');
assert.doesNotMatch(socketApi, /copyTeam/, 'Socket 不应继续接受阵营配置覆盖操作');
assert.doesNotMatch(service, /copyTeam/, '服务层不应保留阵营配置覆盖逻辑');
assert.doesNotMatch(repository, /copyTeam|copy_team|TeamCopyRules/, '仓储接口不应保留阵营配置覆盖能力');
assert.doesNotMatch(mysqlRepository, /copyTeam|buildTeamCopyStatements|TeamCopyRules/, 'MySQL 仓储不应保留阵营复制 SQL');
assert.match(js, /label:\s*['"]探员['"]/, '角色分类应统一称为探员');
assert.doesNotMatch(js, /label:\s*['"]人物['"]/, '换肤分类不应继续显示人物');
assert.match(html, /id="weaponpaints-unsaved-dialog"/, '必须使用自定义未保存提示对话框');
assert.match(html, /id="weaponpaints-unsaved-description"/, '未保存提示必须能显示具体武器和涂装');
assert.match(html, /保存并继续/);
assert.match(html, /放弃更改/);
assert.match(html, /返回编辑/);
assert.match(js, /guardUnsavedChange/, '所有会丢弃草稿的跳转应经过统一保护');
assert.match(js, /formatUnsavedWeaponMessage/, '未保存提示必须包含上一把武器和涂装名称');
assert.match(js, /openGroupFinishes[\s\S]*guardUnsavedChange/, '打开另一把武器的涂装列表前必须检查未保存草稿');
assert.match(js, /async function loadCatalog[\s\S]{0,300}collectEditor\(\)/, '搜索或加载更多前必须收集当前高级参数，避免目录重绘丢失修改');
assert.match(html, /id="weaponpaints-reset-team-btn"/, '必须提供清空当前阵营配置按钮');
assert.match(html, /id="weaponpaints-reset-team-dialog"/, '清空当前阵营必须使用自定义确认对话框');
assert.match(js, /action\(\{\s*action:\s*['"]reset['"],\s*team:\s*state\.team\s*\}\)/, '清空操作只能提交当前阵营');
assert.match(html, /搜索当前阵营的武器、涂装名称或 ID/, '搜索范围必须明确为当前阵营武器和涂装');
assert.match(js, /oppositeTeam/, '当前阵营无结果时必须检查另一阵营');
assert.match(js, /属于[\s\S]*阵营可用武器/, '另一阵营存在结果时必须给出明确提示');
assert.match(html, /weaponpaints-draft\.js/, '页面必须加载可测试的草稿比较模块');
assert.match(css, /\.weaponpaints-toast[^}]*position\s*:\s*fixed/s, '保存反馈应固定在可视区域');
assert.match(css, /\.weaponpaints-unsaved-dialog/, '未保存提示必须使用项目自定义样式');
assert.match(js, /weaponpaints-rarity-/, '皮肤名称应携带稀有度颜色类');
assert.match(js, /grouped/);
assert.match(js, /weaponpaints-finish-flyout/, '选择涂装应打开侧向弹层');
assert.match(js, /weaponpaints-finish-grid/, '涂装弹层应使用缩略图网格');
assert.match(js, /data-wp-finish-close/, '涂装弹层应提供关闭按钮');
assert.match(js, /<img class="weaponpaints-finish-image"[^>]*item\.imageUrl/, '每个涂装选项必须显示本地截图');
assert.doesNotMatch(js, /<details class="weaponpaints-finish-menu"/, '不应继续使用文字下拉菜单');
assert.match(js, /data-wp-default-glove/, '默认手套应直接选择，不应加载全部手套涂装');
assert.match(js, /selectedWeaponKind\s*===\s*['"]gun['"]/, '印花编辑必须限定为枪械');
assert.match(js, /const keychainEditor\s*=\s*state\.selectedWeaponKind\s*===\s*['"]gun['"]/, '挂件编辑必须限定为枪械');
for (const field of ['schema', 'offset-x', 'offset-y', 'wear', 'scale', 'rotation']) {
    assert.match(js, new RegExp(`wp-edit-sticker-${'\\$'}{slot}-${field}`), `印花必须提供 ${field} 高级参数`);
}
for (const field of ['offset-x', 'offset-y', 'offset-z', 'seed']) {
    assert.match(js, new RegExp(`wp-edit-keychain-${field}`), `挂件必须提供 ${field} 高级参数`);
}
assert.match(js, /schema:\s*Number\(/, '保存时必须收集印花 Schema');
assert.match(js, /rotation:\s*Number\(/, '保存时必须收集印花旋转');
assert.doesNotMatch(js, /scale:\s*Number\([^\n]+\|\|\s*1/, '非法的印花缩放值不能被静默改写为 1');
assert.match(js, /offsetZ:\s*Number\(/, '保存时必须收集挂件 Z 偏移');
assert.match(js, /保存此手套/);
assert.match(js, /weaponpaints-target'\)\?\.addEventListener\('change'[\s\S]{0,850}if \(await loadTarget\(\)\) await loadCatalog\(false\)/, '管理员切换玩家后必须同步刷新分组预览');
assert.match(js, /forceRefresh/);
assert.match(js, /stattrak/i);
assert.match(js, /stickers/);
assert.match(js, /item\.imageUrl/);
assert.match(js, /weaponpaints-placeholder\.svg/);
assert.match(js, /<img/);
assert.match(lobbyJs, /window\.__caotaiCupLobbySocket\s*=\s*ws/, '大厅必须公开稳定的已登录 Socket');
assert.match(js, /window\.__caotaiCupLobbySocket/, '换肤面板必须优先使用已登录大厅 Socket');
assert.match(css, /grid-template-columns/);
assert.match(css, /\.weaponpaints-admin-bar\[hidden\]\s*\{[^}]*display\s*:\s*none\s*!important/s, '普通玩家的管理员栏必须保持隐藏');
assert.match(css, /\.weaponpaints-card-image/);
assert.match(css, /\.weaponpaints-finish-grid\s*\{[^}]*grid-template-columns\s*:\s*repeat\(2,/s, '涂装截图必须按两列显示');
assert.match(css, /\.weaponpaints-finish-flyout\.left/, '靠近屏幕右侧时弹层必须支持向左展开');
assert.match(css, /\.weaponpaints-card-status\.current/, '当前使用状态必须有独立样式');
assert.match(css, /\.weaponpaints-card-status\.pending/, '待保存状态必须有独立样式');
assert.doesNotMatch(css, /#weaponpaints-copy-btn/, '不应残留已删除按钮的样式');
assert.match(css, /@media\s*\(max-width:/);
assert.match(
    css,
    /\.weaponpaints-promo\s*\{[^}]*position\s*:\s*fixed[^}]*right\s*:/s,
    '桌面宣传卡片必须固定在屏幕右侧',
);
assert.match(
    css,
    /@media\s*\(max-width:\s*[0-9]+px\)[\s\S]*\.weaponpaints-promo\s*\{[^}]*right\s*:[^}]*bottom\s*:/,
    '窄屏宣传卡片必须缩为右下角悬浮入口',
);
assert.match(css, /@media\s*\(prefers-reduced-motion:\s*reduce\)/, '减少动画模式必须停止皮肤轮播');
assert.match(js, /function setPromoVisibility\(visible\)/, '换肤面板必须统一控制宣传卡片显隐');
assert.match(js, /openPanel\(\)[\s\S]{0,240}setPromoVisibility\(false\)/, '打开换肤面板后必须隐藏宣传卡片');
assert.match(js, /weaponpaints-panel['"]\)\.hidden\s*=\s*true;[\s\S]{0,160}setPromoVisibility\(true\)/, '关闭换肤面板后必须恢复宣传卡片');
assert.match(js, /const api = window\.WeaponPaintsEntry;[\s\S]{0,200}api\.create\(\{/, '换肤入口显隐必须使用独立的身份状态模块');
assert.match(js, /entryApi\.PLAYER_CENTER_EVENT/, '换肤入口必须跟随玩家中心账号会话');
assert.match(js, /entryApi\.ADMIN_EVENT/, '换肤入口必须跟随管理员会话');
const identityLostMatch = js.match(/function handleIdentityLost\(\)[\s\S]*?\r?\n    }\r?\n/);
assert.ok(identityLostMatch, '缺少身份失效处理函数');
assert.doesNotMatch(identityLostMatch[0], /guardUnsavedChange/, '身份失效时必须直接收起面板，不能被未保存更改确认拦截');
assert.match(js, /function resetIdentityScopedState\(\)[\s\S]{0,1200}state\.loadout = null;/, '身份失效后必须清除上一身份的换肤配置');
assert.match(js, /function resetIdentityScopedState\(\)[\s\S]{0,2000}clearDraftSelection\(\);/, '身份失效后必须清除上一身份的编辑草稿');
assert.match(js, /网页换肤总开关已关闭/, '总开关关闭时必须给出明确提示，不能提示成未登录');
assert.doesNotMatch(js, /https?:\/\//i, '换肤 UI 不应依赖远程图片或接口');
assert.match(webPackageScript, /CaorenRelease\.psm1/, '网页打包入口必须载入公共打包模块');
assert.match(webPackageScript, /Copy-ReleaseWebTree/, '网页打包入口必须调用清洁树复制');
assert.match(webPackageCommon, /public[\\\\/]weaponpaints/, '网页主包必须排除独立发布的 WeaponPaints 图片目录');
assert.match(webPackageScript, /weaponpaints-data/, '网页主包必须携带 WeaponPaints 本地目录数据');

console.log('weaponpaints UI checks passed');
