namespace Bot.App;

/// <summary>本地配置页。全部资源内联，不依赖网络，也不监听外网地址。</summary>
public static class WebPage
{
    public const string Html = """
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>聊天机器人</title>
<style>
  :root{--bg:#0f1216;--panel:#171c22;--line:#252c35;--text:#e6e9ee;--dim:#8b97a6;--accent:#4c8dff;--ok:#3ecf8e;--warn:#e8b04b;--err:#ef5f5f}
  *{box-sizing:border-box}
  body{margin:0;background:var(--bg);color:var(--text);font:14px/1.6 "Segoe UI","Microsoft YaHei",sans-serif}
  header{display:flex;align-items:center;gap:12px;padding:14px 20px;border-bottom:1px solid var(--line);background:var(--panel)}
  header h1{font-size:16px;margin:0;font-weight:600}
  .version-pill{display:inline-block;font-size:11px;font-weight:400;color:var(--dim);border:1px solid var(--line);border-radius:99px;padding:1px 7px;margin-left:4px;vertical-align:middle}
  .version-pill:empty{display:none}
  .dot{width:9px;height:9px;border-radius:50%;background:var(--dim)}
  .dot.on{background:var(--ok)}.dot.warn{background:var(--warn)}.dot.err{background:var(--err)}
  #statusText{color:var(--dim);font-size:13px}
  #statusText .warn-toggle{background:#3a2f18;color:var(--warn);border:1px solid #5a4520;border-radius:99px;padding:1px 8px;font-size:12px;cursor:pointer;margin-left:2px}
  #statusText .warn-toggle:hover{filter:brightness(1.18)}
  .warn-popover{position:fixed;top:56px;left:50%;transform:translateX(-50%);width:min(760px,calc(100% - 32px));max-height:min(60vh,480px);overflow:auto;background:var(--panel);border:1px solid var(--line);border-radius:10px;box-shadow:0 18px 50px rgba(0,0,0,.55);z-index:60;padding:12px 14px}
  .warn-popover[hidden]{display:none}
  .warn-popover-head{display:flex;align-items:center;gap:10px;margin-bottom:8px}
  .warn-popover-head strong{font-size:13px;color:var(--warn)}
  .warn-popover-head .ghost{padding:2px 10px;font-size:12px}
  .warn-list{margin:0;padding-left:20px;font-size:12.5px;line-height:1.7;white-space:pre-wrap;word-break:break-word}
  nav{display:flex;gap:6px;padding:10px 20px 0}
  nav button{background:transparent;border:1px solid var(--line);color:var(--dim);padding:7px 14px;border-radius:8px 8px 0 0;cursor:pointer;font-size:13px}
  nav button.active{color:var(--text);border-bottom-color:var(--panel);background:var(--panel)}
  main{padding:16px 20px 40px;max-width:1080px}
  section{display:none}section.active{display:block}
  .card{background:var(--panel);border:1px solid var(--line);border-radius:10px;padding:16px;margin-bottom:14px}
  .card h2{font-size:14px;margin:0 0 12px;color:var(--dim);font-weight:600;letter-spacing:.4px}
  label{display:block;margin:10px 0 4px;color:var(--dim);font-size:12px}
  input,select,textarea{width:100%;background:#0d1116;border:1px solid var(--line);color:var(--text);border-radius:7px;padding:8px 10px;font:inherit;font-size:13px}
  textarea{resize:vertical}
  input[type=checkbox]{width:auto}
  .row{display:flex;gap:14px;flex-wrap:wrap}.row>div{flex:1;min-width:220px}
  .hint{color:var(--dim);font-size:12px;margin-top:4px}
  button.primary{background:var(--accent);border:none;color:#fff;padding:9px 18px;border-radius:8px;cursor:pointer;font-size:13px}
  button.ghost{background:transparent;border:1px solid var(--line);color:var(--text);padding:8px 14px;border-radius:8px;cursor:pointer;font-size:13px}
  table{width:100%;border-collapse:collapse;font-size:12.5px}
  th,td{text-align:left;padding:7px 8px;border-bottom:1px solid var(--line);vertical-align:top}
  th{color:var(--dim);font-weight:500}
  code{font-family:Consolas,monospace;font-size:12px;color:#9fc7ff}
  .tag{display:inline-block;padding:1px 7px;border-radius:99px;background:#1f2a36;color:var(--dim);font-size:11px}
  #chatlog{height:280px;overflow:auto;background:#0d1116;border:1px solid var(--line);border-radius:8px;padding:10px;font-size:13px}
  .msg{margin:6px 0}.msg .who{color:var(--dim);font-size:11px;margin-right:6px}
  .msg.me .who{color:#7fb2ff}
  .toast{position:fixed;right:18px;bottom:18px;background:#1f2a36;border:1px solid var(--line);padding:10px 16px;border-radius:8px;opacity:0;transition:.2s}
  .toast.show{opacity:1}
  .statuspanel{background:#0d1116;border:1px solid var(--line);border-radius:9px;padding:12px;margin-bottom:12px}
  .statusline{display:flex;align-items:center;gap:8px;flex-wrap:wrap}
  .statusline strong{font-size:14px}
  .statgrid{display:grid;grid-template-columns:repeat(auto-fit,minmax(150px,1fr));gap:8px;margin-top:10px}
  .stat{background:#131920;border:1px solid var(--line);border-radius:7px;padding:7px 9px;min-width:0}
  .stat .k{color:var(--dim);font-size:11px;letter-spacing:.3px}
  .stat .v{font-size:12.5px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
  .stat .v.err{color:var(--err);white-space:normal;word-break:break-word}
  tr.clickable{cursor:pointer}
  tr.clickable:hover td{background:#1a212a}
  .meta{display:flex;flex-wrap:wrap;gap:6px 18px;font-size:12px;color:var(--dim);margin:2px 0 12px}
  .meta b{color:var(--text);font-weight:500}
  .conv{background:#0d1116;border:1px solid var(--line);border-radius:8px;margin:8px 0;overflow:hidden}
  .conv-head{display:flex;align-items:center;gap:8px;padding:6px 10px;background:#141a21;border-bottom:1px solid var(--line);font-size:12px;color:var(--dim)}
  details.conv>summary{cursor:pointer;list-style:none}
  details.conv>summary::-webkit-details-marker{display:none}
  details.conv>summary::before{content:'▸';color:var(--dim);font-size:11px}
  details.conv[open]>summary::before{content:'▾'}
  .conv-body{padding:10px;white-space:pre-wrap;word-break:break-word;font-family:Consolas,"Microsoft YaHei",monospace;font-size:12.5px;line-height:1.65;max-height:440px;overflow:auto}
  .role{font-weight:600;font-size:11px;letter-spacing:.6px;text-transform:uppercase}
  .role.system{color:#c9a4ff}.role.user{color:#7fb2ff}.role.assistant{color:#3ecf8e}
  .tag.ok{background:#14352a;color:var(--ok)}
  .tag.warn{background:#3a2f18;color:var(--warn)}
  .tag.err{background:#3a1d1d;color:var(--err)}
  .pager{display:flex;flex-wrap:wrap;align-items:center;gap:6px;margin-top:10px;font-size:12px;color:var(--dim)}
  .pager .grow{flex:1}
  .pager button{padding:2px 9px;border:1px solid var(--line);border-radius:6px;background:transparent;color:var(--text);cursor:pointer;font-size:12px}
  .pager button.current{background:var(--accent);border-color:var(--accent);color:#fff}
  .pager button:disabled{opacity:.4;cursor:default}
  .pager select{width:auto;padding:2px 6px;font-size:12px}
  .modal{position:fixed;inset:0;background:rgba(4,7,11,.74);display:none;align-items:flex-start;justify-content:center;padding:32px 16px;z-index:50;overflow:auto}
  .modal.open{display:flex}
  .modal-box{background:var(--bg);border:1px solid var(--line);border-radius:12px;width:min(960px,100%);padding:16px 18px 22px;box-shadow:0 24px 70px rgba(0,0,0,.55)}
  .modal-head{display:flex;align-items:center;gap:10px;margin-bottom:10px}
  .modal-head h2{font-size:15px;margin:0;font-weight:600}
  .modal-head button{padding:5px 12px}
  .preview-title{font-size:13px;color:var(--accent);margin:16px 0 4px;font-weight:600}
  .sticker-thumb{width:54px;height:54px;object-fit:cover;border-radius:6px;border:1px solid var(--line);background:#0d1116;display:block}
  .sticker-preview{max-width:180px;max-height:180px;border-radius:8px;border:1px solid var(--line);background:#0d1116;display:none;margin-top:6px}
  .sticker-msg{max-width:150px;max-height:150px;border-radius:8px;border:1px solid var(--line);vertical-align:middle;margin-left:4px}
  .sticker-actions button{padding:2px 8px;font-size:12px;margin:0 2px 2px 0}
  .vision-detail-img{max-width:100%;max-height:420px;border:1px solid var(--line);border-radius:8px;background:#0d1116;display:block;margin-bottom:8px}
  .vision-summary-box{background:#0d1116;border:1px solid var(--line);border-radius:8px;padding:10px;margin:8px 0;white-space:pre-wrap;word-break:break-word}
  .vision-meta{font-size:12px;color:var(--dim);line-height:1.9;word-break:break-all}
  .vision-meta b{color:var(--text);font-weight:500}
  .vision-actions{display:flex;gap:6px;flex-wrap:wrap}
  .vision-actions button{padding:2px 8px;font-size:12px}
</style>
</head>
<body>
<header>
  <span class="dot" id="dot"></span>
  <h1>聊天机器人 <span id="appVersion" class="version-pill" title="程序版本"></span></h1>
  <span id="statusText">读取中…</span>
  <span style="flex:1"></span>
  <button class="ghost" onclick="loadStatus()">刷新</button>
</header>
<div id="configWarnings" class="warn-popover" role="dialog" aria-label="配置告警" hidden>
  <div class="warn-popover-head">
    <strong>配置告警</strong>
    <span class="hint" id="configWarningsMeta" style="margin:0"></span>
    <span style="flex:1"></span>
    <button type="button" class="ghost" onclick="closeConfigWarnings()">关闭</button>
  </div>
  <ol class="warn-list" id="configWarningsList"></ol>
</div>
<nav>
  <button data-tab="connect" class="active">连接</button>
  <button data-tab="preview">提示词预览</button>
  <button data-tab="tuning">调参</button>
  <button data-tab="memory">记忆</button>
  <button data-tab="sim">本地试聊</button>
  <button data-tab="sticker">表情包</button>
  <button data-tab="growth">成长记忆</button>
  <button data-tab="vision">识图</button>
  <button data-tab="tools">工具</button>
</nav>
<main>
  <section id="tab-connect" class="active">
    <div class="card">
      <h2>模型</h2>
      <label>API Key</label>
      <input id="llmKey" type="password" placeholder="留空表示不修改">
      <div style="display:flex;gap:8px;margin-top:8px;align-items:center">
        <button class="ghost" onclick="testConn()">测试连接</button>
        <span class="hint" id="testHint" style="margin:0"></span>
      </div>
      <div class="hint" id="llmKeyHint"></div>
      <div class="row">
        <div><label>Base URL</label><input id="llmBase"></div>
        <div><label>模型 id</label><input id="model"></div>
      </div>
      <div class="row">
        <div><label>超时（秒）</label><input id="llmTimeout" type="number"></div>
        <div><label>最大输出 token</label><input id="llmMaxOut" type="number"></div>
      </div>
    </div>
    <div class="card">
      <h2>消息连接</h2>
      <div class="statuspanel">
        <div class="statusline">
          <span class="dot" id="qqDot"></span>
          <strong id="qqStateText">读取中…</strong>
          <span class="tag" id="qqModeTag"></span>
        </div>
        <div class="hint" id="qqSummary" style="margin:5px 0 0">正在读取连接状态…</div>
        <div class="statgrid" id="qqStats"></div>
      </div>
      <label>启用哪一条连接（同一时间只启动选中的一条，切换后需重启）</label>
      <select id="adapter" onchange="updateConnectionFields()">
        <option value="qq">官方 QQ 机器人</option>
        <option value="snowluma">SnowLuma</option>
        <option value="mock">Mock 本地模拟（仅开发试聊）</option>
      </select>
      <div id="qqFields">
        <div class="row">
          <div><label>AppID</label><input id="qqAppId"></div>
          <div><label>AppSecret</label><input id="qqSecret" type="password" placeholder="留空表示不修改"></div>
        </div>
        <div class="hint" id="qqSecretHint"></div>
        <div class="hint">接收模式由程序自动识别：收到 <code>GROUP_MESSAGE_CREATE</code> 即群主开启全量；收到 <code>GROUP_AT_MESSAGE_CREATE</code> 即仅 @。</div>
      </div>
      <div id="snowFields" style="display:none">
        <div class="row">
          <div><label>SnowLuma WebSocket 地址（OneBot v11）</label><input id="snowWsUrl" placeholder="ws://127.0.0.1:3001/"></div>
          <div><label>访问令牌</label><input id="snowToken" type="password" placeholder="留空表示不修改"></div>
        </div>
        <div class="hint" id="snowTokenHint"></div>
        <div style="display:flex;gap:8px;margin-top:8px;align-items:center">
          <button class="ghost" onclick="testSnowLuma()">测试 SnowLuma 连接</button>
          <span class="hint" id="snowTestHint" style="margin:0"></span>
        </div>
        <label>旧消息时限（秒，超过则不触发回复、不入记忆）</label>
        <input id="snowMaxAge" type="number" min="1" max="3600" style="max-width:180px">
        <div class="hint">只接收群聊。SnowLuma 的 OneBot WS 请把消息格式设为数组（array）；令牌只保存在本机配置中。</div>
      </div>
      <div class="hint" id="qqModeHint">机器人只会连接当前运行的这一条；未运行的连接不会在后台连接，也不会回退成 Mock。</div>
    </div>
    <div class="card">
      <h2>人设</h2>
      <div class="row">
        <div><label>机器人名字</label><input id="botName"></div>
        <div><label>预设</label><select id="preset"><option value="economy">省流</option><option value="balanced">平衡</option><option value="experience">体验</option></select></div>
      </div>
      <label>人设描述</label><textarea id="persona" rows="3" style="width:100%;background:#0d1116;border:1px solid var(--line);color:var(--text);border-radius:7px;padding:8px 10px;font:inherit"></textarea>
    </div>
    <button class="primary" onclick="saveConfig()">保存并生效</button>
    <div class="hint" id="saveHint"></div>
  </section>

  <section id="tab-preview">
    <div class="card">
      <h2>总结提示词（当前实际内容，只读）</h2>
      <div class="hint" style="margin-top:0">
        会话结束时追加给模型的最后一条总结指令。这里按当前开关、此刻的全局心情和当前成长列表实时生成；
        关闭的模块不会出现在指令里。完整请求结构（含前缀与历史占位）见下方「提示词框架」。
      </div>
      <div style="display:flex;gap:8px;align-items:center;margin-top:8px;flex-wrap:wrap">
        <button class="ghost" onclick="loadSummaryPrompt()">刷新</button>
        <span class="hint" id="summaryPromptMeta" style="margin:0"></span>
      </div>
      <div id="summaryPromptView" class="conv-body" style="max-height:360px;margin-top:8px">读取中…</div>
    </div>
    <div class="card">
      <h2>提示词框架（结构示例，不读取真实会话）</h2>
      <div class="hint" style="margin-top:0">这里只展示 prompt 的结构、当前规则/立场/人设/字数上限，以及已启用模块的状态占位；&lt;名字&gt;、&lt;时间&gt; 等是占位符。真实记忆和对话请看「本地试聊 → 当前会话」。</div>
      <div id="previewBody" style="margin-top:10px"><div class="hint">读取中…</div></div>
    </div>
  </section>

  <section id="tab-tuning">
    <div class="card">
      <h2>规则（可单独修改）</h2>
      <div class="hint" style="margin-top:0">
        这段文本就是每次请求最前面的「规则」块。占位符 <code>{名字}</code> / <code>{场景}</code> / <code>{字数}</code>
        会在组装时替换成当前机器人名字、群聊或私聊、回复字数上限；不写占位符就是固定文本。
        规则属于冻结的前缀区，保存后当前会话会在下次空闲时自动重建（不用重启）。
      </div>
      <textarea id="rulesText" rows="10" spellcheck="false" style="width:100%;background:#0d1116;border:1px solid var(--line);color:var(--text);border-radius:7px;padding:8px 10px;font:inherit;font-family:Consolas,'Microsoft YaHei',monospace;font-size:12.5px;line-height:1.6"></textarea>
      <div style="display:flex;gap:8px;align-items:center;margin-top:10px;flex-wrap:wrap">
        <button class="primary" onclick="saveRules()">保存规则</button>
        <button class="ghost" onclick="resetRules()">恢复默认</button>
        <span class="hint" id="rulesHint" style="margin:0"></span>
      </div>
    </div>
    <div class="card">
      <h2>立场（独立判断）</h2>
      <div class="hint" style="margin-top:0">
        独立于「规则」的固定模块。可以选择内置版本或自己写；关闭后不进入提示词，也不参与总结。
        保存后会像规则一样，在当前会话空闲时重建前缀（不用重启）。
      </div>
      <label style="display:flex;align-items:center;gap:6px;cursor:pointer">
        <input type="checkbox" id="stanceEnabled" onchange="onStanceToggle()"> 启用立场模块
      </label>
      <div id="stanceControls">
        <label>版本</label>
        <select id="stanceMode" onchange="onStanceModeChange()"></select>
        <div class="hint" id="stanceDesc"></div>
        <label>立场文本</label>
        <textarea id="stanceText" rows="8" spellcheck="false" style="width:100%;background:#0d1116;border:1px solid var(--line);color:var(--text);border-radius:7px;padding:8px 10px;font:inherit"></textarea>
        <div class="hint" id="stanceEditHint"></div>
        <div style="display:flex;gap:8px;align-items:center;margin-top:10px;flex-wrap:wrap">
          <button class="primary" onclick="saveStance()">保存立场</button>
          <button class="ghost" onclick="resetStance()">恢复默认立场</button>
          <span class="hint" id="stanceHint" style="margin:0"></span>
        </div>
      </div>
    </div>
    <div class="card">
      <h2>心情（跨群共享）</h2>
      <div class="hint" style="margin-top:0">
        所有群共用一份心情；只在每个会话开始时冻结进首轮提示词。关闭后不进入提示词、也不参与总结；已有状态保留。
      </div>
      <label style="display:flex;align-items:center;gap:6px;cursor:pointer">
        <input type="checkbox" id="moodEnabled"> 启用心情
      </label>
      <div class="hint" id="moodHint"></div>
      <div style="margin-top:8px">当前：<b id="moodValue">—</b> <span class="hint" id="moodAt" style="margin:0"></span></div>
      <div class="hint" id="moodGuidance"></div>
      <div style="display:flex;gap:8px;align-items:center;margin-top:10px;flex-wrap:wrap">
        <button class="ghost" onclick="clearMind('mood')">重置为普通</button>
        <button class="primary" onclick="saveMindSettings()">保存开关</button>
        <span class="hint" id="mindHint" style="margin:0"></span>
      </div>
    </div>
    <div class="card">
      <h2>参数（改动「破坏缓存」项后会在下次空闲时自动重建会话）</h2>
      <div class="hint" style="margin-top:0">图片识别参数已移到「识图」页的「识图设置」，表情包参数在「表情包」页的全局设置里修改，成长记忆参数在「成长记忆」页修改，工具参数在「工具」页管理。</div>
      <div id="params"></div>
    </div>
    <button class="primary" onclick="saveParams()">保存参数</button>
  </section>

  <section id="tab-memory">
    <div class="card">
      <h2>记忆范围</h2>
      <div style="display:flex;align-items:center;gap:12px;flex-wrap:wrap">
        <label style="margin:0;display:flex;align-items:center;gap:6px;cursor:pointer"><input type="checkbox" id="mergeToggle" onchange="setMemoryMerge(this.checked)"> 合并两边同名人物和关联事件</label>
        <span class="hint" id="mergeHint" style="margin:0"></span>
      </div>
      <div class="hint">默认开启且不逐人确认：同名人物直接当成同一人。新对话只写当前连接的原始库，合并只用于读取和展示。</div>
    </div>
    <div class="card">
      <h2>人物</h2>
      <table><thead><tr><th>名字</th><th>性格</th><th>评价</th><th>记忆</th><th>发言</th><th></th></tr></thead><tbody id="persons"></tbody></table>
      <div id="personsPager"></div>
    </div>
    <div class="card">
      <h2>事件</h2>
      <div style="display:flex;gap:8px;margin-bottom:10px"><input id="eventQuery" placeholder="搜索详情…"><button class="ghost" onclick="searchEvents()">搜索</button></div>
      <table><thead><tr><th>时间</th><th>详情</th><th>类型</th><th>状态</th><th>注入</th><th></th></tr></thead><tbody id="events"></tbody></table>
      <div class="hint">琐事按创建时间达到归档天数（默认 31 天）自动归档；重要事项不自动归档。已归档的琐事改为重要会立即恢复。</div>
      <div id="eventsPager"></div>
    </div>
    <div class="card">
      <h2>回滚</h2>
      <div style="display:flex;gap:8px"><input id="batchId" placeholder="batch_id"><button class="ghost" onclick="rollback()">按批次回滚</button></div>
    </div>
  </section>

  <section id="tab-sim">
    <div class="card">
      <h2>本地试聊（仅 Mock 适配器可用）</h2>
      <div id="chatlog"></div>
      <div style="display:flex;gap:8px;margin-top:10px">
        <input id="simInput" placeholder="输入一句话，回车发送">
        <button class="primary" onclick="simulate()">发送</button>
      </div>
      <div class="hint">这条链路走的是真实运行时：触发决策、三区组装、记忆检索、气泡切分都会执行，只有 QQ 发送是假的。</div>
    </div>
    <div class="card">
      <h2>当前会话</h2>
      <div class="hint" style="margin:-4px 0 10px">点任意一行可以查看这个会话真正发给 API 的 messages（前缀区 + 历史 + 动态尾部）；会话结束/空闲后仍可查看上一次。</div>
      <table><thead><tr><th>会话</th><th>状态</th><th>接收</th><th>轮次</th><th>待回</th><th>最近活动</th><th>前缀哈希</th><th></th></tr></thead><tbody id="sessions"></tbody></table>
    </div>
  </section>

  <section id="tab-sticker">
    <div class="card">
      <h2>全局设置（关键词与阈值在每张图片上单独设置）</h2>
      <div class="row">
        <div><label>总开关</label><input type="checkbox" id="stickerEnabled"></div>
        <div><label>触发概率（全局）</label><input id="stickerProbability" type="number" min="0" max="1" step="0.01"></div>
        <div><label>触发最低权重（全局）</label><input id="stickerMinWeight" type="number" min="0.1" max="100" step="0.1"></div>
        <div><label>同一聊天冷却（秒）</label><input id="stickerCooldown" type="number" min="0" max="3600" step="1"></div>
        <div><label>没有 msg_id 时按主动消息发送</label><input type="checkbox" id="stickerActive"></div>
      </div>
      <div style="display:flex;gap:8px;align-items:center;margin-top:12px">
        <button class="primary" onclick="saveStickerSettings()">保存全局设置</button>
        <span class="hint" id="stickerSettingsHint" style="margin:0"></span>
      </div>
      <div class="hint" style="margin-top:8px">
        <b>@ 模式</b>：每条入站消息都带 <code>msg_id</code>，表情包作为被动回复紧跟正文发出，不占主动消息频控。<br>
        <b>全量模式</b>：旁听到的普通消息同样带 <code>msg_id</code>，仍走被动回复；只有主动接话（<code>active_tick_sec</code>）
        或这批消息已超过 5 分钟时没有 <code>msg_id</code>，只能按主动消息发送——就是上面那个开关。
      </div>
    </div>

    <div class="card">
      <h2 id="stickerFormTitle">上传表情包</h2>
      <div class="row">
        <div style="flex:2">
          <label>图片（png / jpg / gif / webp，≤ 4MB）</label>
          <input id="stickerFile" type="file" accept="image/png,image/jpeg,image/gif,image/webp">
          <div class="hint">编辑时留空 = 保留原图。</div>
          <label>关键词（逗号 / 分号 / 换行分隔）</label>
          <textarea id="stickerKeywords" rows="3" placeholder="笑死, 哈哈哈:1.5, 无语"></textarea>
          <div class="hint">写法：<code>笑死</code> = 每次命中 1 分；<code>笑死:2</code> = 每次命中 2 分。同一段回复里出现 N 次就算 N 份。阈值是全局的（上方设置），所有图片共用。</div>
          <div class="row">
            <div><label>启用</label><input type="checkbox" id="stickerItemEnabled" checked></div>
          </div>
        </div>
        <div style="flex:1;min-width:200px">
          <label>预览</label>
          <img id="stickerPreview" class="sticker-preview" alt="表情包预览">
        </div>
      </div>
      <div style="display:flex;gap:8px;margin-top:14px">
        <button class="primary" onclick="saveSticker()" id="stickerSaveBtn">上传并保存</button>
        <button class="ghost" onclick="resetStickerForm()">清空 / 取消编辑</button>
      </div>
      <div class="hint" id="stickerSaveHint"></div>
    </div>

    <div class="card">
      <h2>图片库</h2>
      <table>
        <thead><tr><th>预览</th><th>关键词</th><th>状态</th><th>使用次数</th><th>最近发送</th><th>操作</th></tr></thead>
        <tbody id="stickers"></tbody>
      </table>
      <div class="hint">匹配顺序：得分（命中次数 × 权重之和）达到全局阈值 → 取得分最高的一张（同分取 id 小的）→ 按全局概率决定发不发。使用次数只统计真正发出去的。</div>
    </div>

    <div class="card">
      <h2>试算（只算不发）</h2>
      <div style="display:flex;gap:8px">
        <input id="stickerTestText" placeholder="粘一段机器人会说的回复，例如：笑死，好啊那就这么定了">
        <button class="ghost" onclick="testSticker()">试算</button>
      </div>
      <div id="stickerTestResult" style="margin-top:10px"></div>
    </div>

    <div class="card">
      <h2>最近命中</h2>
      <table>
        <thead><tr><th>时间</th><th>聊天</th><th>图片</th><th>得分 / 阈值</th><th>概率 / roll</th><th>方式</th><th>结果</th></tr></thead>
        <tbody id="stickerLog"></tbody>
      </table>
      <div id="stickerLogPager"></div>
      <div class="hint">「概率不过」= 命中了但骰子没过；「无 msg_id」= 没有可被动回复的消息且主动发送已关闭；「失败」= 上传或发送被 QQ 拒绝，看日志。</div>
    </div>
  </section>

  <section id="tab-growth">
    <div class="card">
      <h2>成长记忆（跨群共享）</h2>
      <div class="hint" style="margin-top:0">
        会话结束时只收集成长观察（证据须来自机器人本会话的真实回复）；同一模式在多个不同会话重复出现后才会晋级。只有“稳定”条目会进入新会话的冻结前缀，自然体现为说话习惯与性格倾向，不覆盖固定人设、立场和规则。关闭后不进入提示词、不收集观察；已有条目保留。
      </div>
      <label style="display:flex;align-items:center;gap:6px;cursor:pointer">
        <input type="checkbox" id="growthEnabled"> 启用成长记忆
      </label>
      <label for="growthDirection" style="margin-top:10px">成长方向（可选，只用于引导总结时的观察，不直接写入主提示词，最多 300 字）</label>
      <textarea id="growthDirection" rows="2" maxlength="300" placeholder="例如：可以更活泼、更爱开玩笑，但不要变得刻薄" style="width:100%;background:#0d1116;border:1px solid var(--line);color:var(--text);border-radius:7px;padding:8px 10px;font:inherit"></textarea>
      <div class="row">
        <div>
          <label for="growthEmergingSessions">形成中门槛（不同会话数，1–20）</label>
          <input id="growthEmergingSessions" type="number" min="1" max="20" step="1">
        </div>
        <div>
          <label for="growthStableSessions">稳定门槛（不同会话数，2–50）</label>
          <input id="growthStableSessions" type="number" min="2" max="50" step="1">
        </div>
        <div>
          <label for="growthMaxActiveTraits">活动条目上限（1–50）</label>
          <input id="growthMaxActiveTraits" type="number" min="1" max="50" step="1">
        </div>
      </div>
      <div class="row">
        <div>
          <label for="growthMaxStableTraits">稳定条目上限（1–30）</label>
          <input id="growthMaxStableTraits" type="number" min="1" max="30" step="1">
        </div>
        <div>
          <label for="growthMaxStableChars">稳定层总字数上限（50–1000）</label>
          <input id="growthMaxStableChars" type="number" min="50" max="1000" step="10">
        </div>
        <div>
          <label for="growthMaxObservations">每次总结最多观察数（1–10）</label>
          <input id="growthMaxObservations" type="number" min="1" max="10" step="1">
        </div>
      </div>
      <div class="row">
        <div>
          <label for="growthActiveDecayDays">观察/形成中归档天数（无新证据，1–3650）</label>
          <input id="growthActiveDecayDays" type="number" min="1" max="3650" step="1">
        </div>
        <div>
          <label for="growthStableDecayDays">稳定降级天数（无新证据，1–3650）</label>
          <input id="growthStableDecayDays" type="number" min="1" max="3650" step="1">
        </div>
        <div>
          <label for="growthMaxTextChars">单条描述最长字数（10–80）</label>
          <input id="growthMaxTextChars" type="number" min="10" max="80" step="1">
        </div>
      </div>
      <div class="row">
        <div>
          <label for="growthMaxQuoteChars">证据原文最长字数（4–60）</label>
          <input id="growthMaxQuoteChars" type="number" min="4" max="60" step="1">
        </div>
      </div>
      <div class="hint">
        门槛必须满足：稳定门槛 ＞ 形成中门槛；稳定条目上限 ≤ 活动条目上限；稳定层总字数上限 ≥ 单条描述最长字数。修改后保存即可，新设置对之后的总结与趋势判断生效；已经进入活动会话的冻结前缀不会立即改变，已稳定的存量条目也不会因调低上限被自动裁剪，需要时可在下方手动归档。
      </div>
      <div style="display:flex;gap:8px;align-items:center;margin-top:10px;flex-wrap:wrap">
        <button class="primary" onclick="saveGrowthSettings()">保存成长设置</button>
        <button class="ghost" onclick="clearGrowthMemory()">清空成长记忆</button>
        <span class="hint" id="growthActionHint" style="margin:0"></span>
      </div>
      <div class="hint" id="growthHint" style="margin-top:8px"></div>
    </div>
    <div class="card">
      <h2>成长条目与证据</h2>
      <div class="hint" id="growthStats"></div>
      <div id="growthTraits" style="margin-top:10px"></div>
      <details style="margin-top:10px">
        <summary class="hint" style="cursor:pointer">最近变化记录</summary>
        <div id="growthHistory" class="hint" style="margin-top:6px"></div>
      </details>
    </div>
  </section>

  <section id="tab-vision">
    <div class="card">
      <h2>识图状态</h2>
      <div class="statuspanel">
        <div class="statusline"><span class="dot" id="visionDot"></span><strong id="visionModeText">读取中…</strong><span class="tag" id="visionEngineTag"></span></div>
        <div class="hint" id="visionEngineHint" style="margin:5px 0 0"></div>
        <div class="hint" id="visionSettingsHint" style="margin:4px 0 0"></div>
      </div>
      <div class="statgrid" id="visionStats"></div>
      <div style="display:flex;gap:8px;align-items:center;margin-top:12px;flex-wrap:wrap">
        <button class="ghost" onclick="refreshVision()">刷新</button>
        <button class="ghost" onclick="cleanupVisionCache()">清理过期/超限</button>
        <button class="ghost" style="color:var(--err)" onclick="clearVisionCache()">清空全部缓存</button>
        <span class="hint" id="visionCleanupHint" style="margin:0"></span>
      </div>
      <div class="hint">识别方式与参数在下方「识图设置」中修改：off=关闭 / ocr=本地 OCR / ds=DeepSeek 识图。ds 模式只识别真正进入对话的图片（回复、背景或环境历史用到的图片；@/回复机器人的纯图会直接识图），不进入对话的图片不会调用 API，以免浪费 token；OCR 模式不写缓存。</div>
    </div>

    <div class="card">
      <h2>识图设置</h2>
      <div class="hint" style="margin-top:0">原「调参 → 图片识别」分组已整组移到这里。选择 <code>image_recognition_mode</code> 可在 off / ocr / ds 间切换，其余 OCR、DeepSeek 识图与缓存参数都在这里；改动后点保存即可生效（仍支持按群覆盖）。</div>
      <div id="visionParams" style="margin-top:6px"><div class="hint">读取中…</div></div>
      <div style="display:flex;gap:8px;align-items:center;margin-top:12px;flex-wrap:wrap">
        <button class="primary" onclick="saveVisionParams()">保存识图设置</button>
        <span class="hint" id="visionParamsHint" style="margin:0"></span>
      </div>
    </div>

    <div class="card">
      <h2>缓存图片</h2>
      <div class="hint" style="margin-top:0">DeepSeek 识图成功后按「图片内容哈希 + 参数档位」缓存在本机；同一张图再次出现直接复用摘要、不再调用 API。删除、过期清理都会同时删掉对应预览图片。</div>
      <div class="row" style="margin-top:10px">
        <div><label>搜索（摘要 / 指纹 / 档位）</label><input id="visionQuery" placeholder="输入关键词后回车" onkeydown="if(event.key==='Enter')searchVision()"></div>
        <div><label>档位筛选</label><select id="visionProfileFilter" onchange="searchVision()"><option value="">全部档位</option></select></div>
        <div><label>排序</label><select id="visionSort" onchange="searchVision()">
          <option value="recent">最近命中 / 生成</option>
          <option value="created">最近生成</option>
          <option value="hits">命中次数</option>
        </select></div>
      </div>
      <div style="display:flex;gap:8px;align-items:center;margin:8px 0;flex-wrap:wrap">
        <button class="ghost" onclick="searchVision()">查询</button>
        <button class="ghost" style="color:var(--err)" onclick="deleteSelectedVision()">删除选中</button>
        <span class="hint" id="visionCacheMeta" style="margin:0"></span>
        <span class="hint" style="margin:0">（点击行首复选框可多选）</span>
      </div>
      <table>
        <thead><tr><th style="width:28px"><input type="checkbox" id="visionSelectAll" onchange="toggleAllVision()"></th><th>预览</th><th>摘要</th><th>指纹</th><th>档位</th><th>命中</th><th>最近命中</th><th>操作</th></tr></thead>
        <tbody id="visionCacheRows"></tbody>
      </table>
      <div id="visionCachePager"></div>
    </div>

    <div class="card">
      <h2>测试识别（不写缓存）</h2>
      <div class="hint" style="margin-top:0">直接用当前配置调用一次 DeepSeek 识图，不读写缓存、不计入聊天记录；用来确认 API Key、Base URL、模型与输出字数效果。</div>
      <div class="row" style="margin-top:10px">
        <div style="flex:1">
          <label>选一张本地图片（png / jpg / gif / webp，≤ 10MB）</label>
          <input id="visionTestFile" type="file" accept="image/png,image/jpeg,image/gif,image/webp">
          <div style="display:flex;gap:8px;align-items:center;margin-top:10px;flex-wrap:wrap">
            <button class="primary" onclick="testVision()" id="visionTestBtn">测试识别</button>
            <span class="hint" id="visionTestHint" style="margin:0"></span>
          </div>
        </div>
        <div style="min-width:180px">
          <label>预览</label>
          <img id="visionTestPreview" class="sticker-preview" alt="测试图片预览">
        </div>
      </div>
      <div id="visionTestResult" style="margin-top:10px"></div>
    </div>

    <div class="card">
      <h2>最近识图记录</h2>
      <table>
        <thead><tr><th>时间</th><th>聊天</th><th>指纹</th><th>结果</th><th>耗时</th><th>Token</th><th>摘要 / 错误</th></tr></thead>
        <tbody id="visionLog"></tbody>
      </table>
      <div id="visionLogPager"></div>
      <div class="hint">命中缓存不调用 API、不计 token。结果：命中缓存 / 调用成功 / 失败 / 超时 / 空结果 / 屏蔽词 / 每日上限 / 不支持格式 / 共用调用。</div>
    </div>
  </section>
  <section id="tab-tools">
    <div class="hint" style="margin:4px 0 12px">
      工具节只列出已启用的工具；全部关闭时整节不会出现在提示词中。模型需要时输出工具指令，由程序执行并把结果回传给模型；
      工具指令和工具结果不会直接发给用户。联网搜索复用当前模型的 DeepSeek API Key，需要官方 Base URL 支持 Search API。
      工具节属于冻结前缀，切换后当前会话会在下次空闲时重建。
    </div>
    <div id="toolCards"><div class="card"><div class="hint">读取中…</div></div></div>
  </section>
</main>
<div class="modal" id="sessionModal" onclick="if(event.target===this)closeSession()">
  <div class="modal-box">
    <div class="modal-head">
      <span class="dot" id="sessionDot"></span>
      <h2 id="sessionTitle">会话</h2>
      <span style="flex:1"></span>
      <button class="ghost" onclick="refreshSession()">刷新</button>
      <button class="ghost" onclick="closeSession()">关闭</button>
    </div>
    <div id="sessionBody"></div>
  </div>
</div>
<div class="modal" id="toolModal" onclick="if(event.target===this)closeToolDetail()">
  <div class="modal-box">
    <div class="modal-head">
      <h2 id="toolModalTitle">联网搜索详情</h2>
      <span style="flex:1"></span>
      <button class="ghost" onclick="closeToolDetail()">关闭</button>
    </div>
    <div id="toolModalBody"></div>
  </div>
</div>
<div class="modal" id="visionModal" onclick="if(event.target===this)closeVisionDetail()">
  <div class="modal-box">
    <div class="modal-head">
      <h2>识图缓存详情</h2>
      <span style="flex:1"></span>
      <button class="ghost" onclick="closeVisionDetail()">关闭</button>
    </div>
    <div id="visionModalBody"></div>
  </div>
</div>
<div class="toast" id="toast"></div>
<script>
let cfg = null, params = [], statusWarnings = [], warningsOpen = false;

function toast(msg){const t=document.getElementById('toast');t.textContent=msg;t.classList.add('show');setTimeout(()=>t.classList.remove('show'),2200);}
function api(path, opts){return fetch(path, opts).then(async r=>{const t=await r.text();let j=null;try{j=JSON.parse(t)}catch{} if(!r.ok) throw new Error((j&&j.error)||t);return j;});}

document.querySelectorAll('nav button').forEach(b=>b.onclick=()=>{
  document.querySelectorAll('nav button').forEach(x=>x.classList.remove('active'));
  document.querySelectorAll('section').forEach(x=>x.classList.remove('active'));
  b.classList.add('active');
  document.getElementById('tab-'+b.dataset.tab).classList.add('active');
  if(b.dataset.tab==='memory'){loadMergeState();loadPersons();loadEvents();}
  if(b.dataset.tab==='preview'){loadPromptFramework();loadSummaryPrompt();}
  if(b.dataset.tab==='tuning'){loadParams();loadRules();loadStance();loadMind();}
  if(b.dataset.tab==='growth'){loadGrowth();}
  if(b.dataset.tab==='connect')loadStatus();
  if(b.dataset.tab==='sim'){loadStatus();}
  if(b.dataset.tab==='sticker'){loadStickers();loadStickerSettings();loadStickerLog();}
  if(b.dataset.tab==='vision'){refreshVision();}
  if(b.dataset.tab==='tools'){loadToolsTab();}
});

const STATE_TEXT = {Idle:'空闲', Active:'激活', Summarizing:'总结中', Closed:'已结束'};

function fmtTime(v){
  if(!v) return '—';
  const d = new Date(v);
  return isNaN(d.getTime()) ? String(v) : d.toLocaleString('zh-CN',{hour12:false});
}
function fmtUnix(sec){
  if(!sec) return '—';
  const d = new Date(sec*1000);
  return isNaN(d.getTime()) ? String(sec) : d.toLocaleString('zh-CN',{hour12:false});
}
function fmtNum(v){return (v==null)?'—':Number(v).toLocaleString('en-US');}

function adapterDot(state){
  if(state==='online') return 'dot on';
  if(state==='mock'||state==='connecting'||state==='pending-restart') return 'dot warn';
  return 'dot err';
}

function renderQqStatus(s){
  const a = s.adapterStatus || {};
  document.getElementById('qqDot').className = adapterDot(a.state);
  const mode = s.adapter==='qq' ? '官方 QQ 机器人' : s.adapter==='snowluma' ? 'SnowLuma' : s.adapter==='mock' ? 'Mock 本地模拟' : (s.adapter||'—');
  document.getElementById('qqModeTag').textContent = mode;
  document.getElementById('qqStateText').textContent =
    a.state==='online' ? '连接正常' :
    a.state==='connecting' ? '连接中…' :
    a.state==='reconnecting' ? '连接已断开，重连中' :
    a.state==='mock' ? '未接入 QQ（本地模拟）' :
    a.state==='pending-restart' ? '等待重启生效' :
    a.state==='error' ? '配置异常' : '未运行';

  const summary = document.getElementById('qqSummary');
  summary.textContent = a.summary || '—';
  summary.style.color = a.online ? 'var(--dim)'
    : (a.state==='mock'||a.state==='connecting'||a.state==='pending-restart')
      ? 'var(--warn)' : 'var(--err)';

  const items = [
    ['当前连接', a.state==='mock' ? '未接入 QQ' : (a.online ? '正常' : '未连接')],
    ['最近收到消息', fmtTime(a.lastInboundAt)],
    ['收 / 发', `${fmtNum(a.inboundCount)} / ${fmtNum(a.outboundCount)}`],
    ['心跳 ack', fmtTime(a.lastHeartbeatAt)],
    ['重连次数', fmtNum(a.reconnects)],
    ['能力', a.receivesAllGroupMessages ? '可旁听全群消息' : '仅已确认 @ 的消息'],
  ];
  if(a.sessionId) items.push(['网关 session', a.sessionId]);
  if(a.gatewayUrl) items.push(['网关地址', a.gatewayUrl]);
  if(a.lastError) items.push(['最近错误', a.lastError, true]);

  let html = items.map(([k,v,isErr])=>
    `<div class="stat" title="${esc(v)}"><div class="k">${esc(k)}</div><div class="v ${isErr?'err':''}">${esc(v)}</div></div>`).join('');
  if(a.detail){
    html += `<div class="stat" style="grid-column:1/-1"><div class="k">说明</div><div class="v" style="white-space:normal;word-break:break-word">${esc(a.detail)}</div></div>`;
  }
  document.getElementById('qqStats').innerHTML = html;
}

function stateTag(st){
  const tone = st==='Active' ? 'ok' : st==='Summarizing' ? 'warn' : '';
  return `<span class="tag ${tone}">${esc(STATE_TEXT[st]||st)}</span>`;
}

function renderSessions(s){
  const tb=document.getElementById('sessions'); tb.innerHTML='';
  const chats=s.chats||[];
  chats.forEach(c=>{
    const name = c.displayName || c.chatId;
    const sub = c.displayName ? `<div><code style="font-size:11px">${esc(c.chatId)}</code></div>` : '';
    const viewId = c.sessionId || c.lastSessionId;
    const canOpen = !!viewId;
    const hear = c.receivesAll===true ? '<span class="tag ok">全量</span>'
      : c.receivesAll===false ? '<span class="tag">仅@</span>' : '<span class="hint">未知</span>';
    const action = canOpen
      ? `<span class="tag" style="color:var(--accent)">${c.sessionId ? '查看 API 对话' : '查看上次对话'}</span>`
      : '<span class="hint">未开会话</span>';
    const click = canOpen ? `onclick="openSession('${esc(viewId)}')"` : '';
    tb.innerHTML += `<tr class="${canOpen?'clickable':''}" ${click}>
      <td>${esc(name)}${sub}</td>
      <td>${stateTag(c.state)}</td>
      <td>${hear}</td>
      <td>${c.turnCount}</td>
      <td>${c.pendingCount}</td>
      <td>${fmtTime(c.lastActivityAt)}</td>
      <td><code>${short(c.prefixHash)}</code></td>
      <td>${action}</td></tr>`;
  });
  if(!chats.length) tb.innerHTML='<tr><td colspan="8" style="color:var(--dim)">还没有会话。发一句话触发一次回复，这里就会出现"进行中的会话"。</td></tr>';
}

function renderConfigWarnings(){
  const panel = document.getElementById('configWarnings');
  if(!panel) return;
  const btn = document.querySelector('#statusText .warn-toggle');
  if(btn){
    btn.setAttribute('aria-expanded', warningsOpen ? 'true' : 'false');
    btn.title = warningsOpen ? '点击收起配置告警' : '点击查看配置告警详情';
  }
  if(!statusWarnings.length){
    panel.hidden = true;
    warningsOpen = false;
    return;
  }
  const list = document.getElementById('configWarningsList');
  const meta = document.getElementById('configWarningsMeta');
  list.innerHTML = statusWarnings.map(x=>`<li>${esc(x)}</li>`).join('');
  meta.textContent = `共 ${statusWarnings.length} 条 · 参数校验/合并时的提示`;
  panel.hidden = !warningsOpen;
}

function toggleConfigWarnings(){
  if(!statusWarnings.length) return;
  warningsOpen = !warningsOpen;
  renderConfigWarnings();
}

function closeConfigWarnings(){
  warningsOpen = false;
  renderConfigWarnings();
}

document.addEventListener('click', e=>{
  if(!warningsOpen) return;
  const panel = document.getElementById('configWarnings');
  const btn = document.querySelector('#statusText .warn-toggle');
  if(panel && !panel.contains(e.target) && !(btn && btn.contains(e.target))) closeConfigWarnings();
});

document.addEventListener('keydown', e=>{
  if(e.key==='Escape' && warningsOpen) closeConfigWarnings();
});

async function loadStatus(){
  try{
    const s = await api('/api/status');
    const verEl = document.getElementById('appVersion');
    if(verEl && s.version) verEl.textContent = 'v' + s.version;
    const a = s.adapterStatus || {};
    document.getElementById('dot').className = adapterDot(a.state);
    let text = `${s.adapter==='qq'?'官方 QQ':s.adapter==='snowluma'?'SnowLuma':s.adapter==='mock'?'Mock 模拟':s.adapter} · ${s.persons} 人 / ${s.events} 事件 · ${s.stickers||0} 张表情包 · 今日 ${s.todayTokens} token`;
    if(s.adapter!=='mock' && !a.online) text += ' · 未连接';
    if(s.connection?.pendingRestart) text += ' · 已切换，待重启';
    const statusEl = document.getElementById('statusText');
    statusEl.textContent = text;
    statusWarnings = Array.isArray(s.warnings) ? s.warnings.map(x=>String(x)) : [];
    if(statusWarnings.length){
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'warn-toggle';
      btn.textContent = statusWarnings.length + ' 条配置告警';
      btn.addEventListener('click', ev=>{ ev.stopPropagation(); toggleConfigWarnings(); });
      statusEl.append(document.createTextNode(' · '));
      statusEl.append(btn);
    } else {
      warningsOpen = false;
    }
    renderConfigWarnings();
    renderQqStatus(s);
    renderSessions(s);
  }catch(e){toast('状态读取失败：'+e.message);}
}

async function testConn(){
  const hint=document.getElementById('testHint');
  hint.textContent='测试中…';
  try{
    const r=await api('/api/test',{method:'POST'});
    hint.textContent = r.ok
      ? `连通 OK · ${r.model} · ${r.latencyMs}ms · 命中 ${r.usage.hit} / 未命中 ${r.usage.miss}`
      : ('失败：' + (r.error||'未知错误'));
  }catch(e){ hint.textContent='失败：'+e.message; }
}

async function testSnowLuma(){
  const hint=document.getElementById('snowTestHint');
  hint.textContent='正在连接并登录…';
  try{
    const r=await api('/api/test/snowluma',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({
      wsUrl:document.getElementById('snowWsUrl').value.trim(),
      accessToken:document.getElementById('snowToken').value
    })});
    hint.textContent=r.ok ? ('连通 OK · '+(r.message||'')) : ('失败：'+(r.error||'未知错误'));
    hint.style.color=r.ok?'var(--ok)':'var(--err)';
  }catch(e){hint.textContent='失败：'+e.message;hint.style.color='var(--err)';}
}

function updateConnectionFields(){
  const chosen=document.getElementById('adapter').value;
  document.getElementById('qqFields').style.display=chosen==='qq'?'':'none';
  document.getElementById('snowFields').style.display=chosen==='snowluma'?'':'none';
  document.getElementById('qqModeHint').textContent = chosen==='snowluma'
    ? '保存后只启动 SnowLuma；官方 QQ 网关不会连接。若之前运行的是官方 QQ，需要重启。'
    : chosen==='qq' ? '保存后只启动官方 QQ；SnowLuma 不会连接。若之前运行的是 SnowLuma，需要重启。'
    : 'Mock 只用于本地试聊，使用独立目录，不会写入官方或 SnowLuma 的真实记忆库。';
}

async function loadMergeState(){
  try{
    const s=await api('/api/status');
    document.getElementById('mergeToggle').checked=!!s.connection?.mergedEnabled;
    const hint=document.getElementById('mergeHint');
    if(s.connection?.mergedEnabled && !s.connection?.otherAvailable){
      hint.textContent='已开启；另一边的记忆库尚不可用或还没有数据，当前只显示本连接。';
    }else if(s.connection?.mergedActive){
      hint.textContent='已开启：同名人物和关联事件已合成一份显示。';
    }else{
      hint.textContent='已关闭：只显示当前连接自己的记忆。';
    }
  }catch(e){document.getElementById('mergeHint').textContent='读取失败：'+e.message;}
}

async function setMemoryMerge(enabled){
  try{
    const r=await api('/api/memory/merge',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({enabled})});
    toast(r.enabled ? '已开启合并；当前会话下次空闲后重建' : '已关闭合并；当前会话下次空闲后重建');
    await loadMergeState(); await loadStatus(); await loadPersons(); await loadEvents();
  }catch(e){
    toast('保存失败：'+e.message); await loadMergeState();
  }
}

async function loadConfig(){
  cfg = await api('/api/config');
  document.getElementById('llmKeyHint').textContent = cfg.llm.apiKeySet ? '已设置（留空不修改）' : '未设置';
  document.getElementById('llmBase').value = cfg.llm.baseUrl||'';
  document.getElementById('model').value = cfg.parameters?.model || 'deepseek-chat';
  document.getElementById('llmTimeout').value = cfg.llm.timeoutSeconds;
  document.getElementById('llmMaxOut').value = cfg.llm.maxOutputTokens;
  document.getElementById('adapter').value = cfg.connection?.type || cfg.qq.adapter || 'qq';
  document.getElementById('qqAppId').value = cfg.qq.appId||'';
  document.getElementById('qqSecretHint').textContent =
    `AppID：${cfg.qq.appId?'已填':'未填'} · AppSecret：${cfg.qq.secretSet?'已设置（留空不修改）':'未设置'}`;
  document.getElementById('snowWsUrl').value = cfg.snowLuma?.wsUrl||'';
  document.getElementById('snowMaxAge').value = cfg.snowLuma?.maxEventAgeSeconds||120;
  document.getElementById('snowTokenHint').textContent = cfg.snowLuma?.accessTokenSet ? '访问令牌已设置（留空不修改）' : '访问令牌未设置';
  updateConnectionFields();
  document.getElementById('botName').value = cfg.persona.botName||'';
  document.getElementById('persona').value = cfg.persona.persona||'';
  document.getElementById('preset').value = cfg.preset||'balanced';
}

async function saveConfig(){
  // 重新取一份配置再改：cfg 是页面加载时的快照，直接回传会把别的页签刚保存的内容（比如规则块）覆盖掉。
  cfg = await api('/api/config');
  const body = JSON.parse(JSON.stringify(cfg));
  body.llm.apiKey = document.getElementById('llmKey').value;
  body.llm.baseUrl = document.getElementById('llmBase').value;
  body.llm.timeoutSeconds = +document.getElementById('llmTimeout').value;
  body.llm.maxOutputTokens = +document.getElementById('llmMaxOut').value;
  const chosen = document.getElementById('adapter').value;
  body.connection = body.connection || {};
  body.connection.type = chosen;
  body.qq.adapter = chosen === 'qq' ? 'qq' : 'mock';
  body.qq.appId = document.getElementById('qqAppId').value;
  const secret = document.getElementById('qqSecret').value;
  if(secret) body.qq.secret = secret;
  body.snowLuma = body.snowLuma || {};
  body.snowLuma.wsUrl = document.getElementById('snowWsUrl').value.trim();
  body.snowLuma.maxEventAgeSeconds = Math.max(1, +document.getElementById('snowMaxAge').value || 120);
  const snowToken = document.getElementById('snowToken').value;
  if(snowToken) body.snowLuma.accessToken = snowToken;
  body.persona.botName = document.getElementById('botName').value;
  body.persona.persona = document.getElementById('persona').value;
  body.preset = document.getElementById('preset').value;
  body.parameters = body.parameters||{};
  body.parameters.model = document.getElementById('model').value;
  try{
    const r = await api('/api/config',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)});
    document.getElementById('saveHint').textContent = '已保存' + ((r.warnings&&r.warnings.length)?('；告警：'+r.warnings.join('；')):'');
    document.getElementById('llmKey').value='';document.getElementById('qqSecret').value='';document.getElementById('snowToken').value='';
    await loadConfig();
    await loadStatus();
    await loadPromptFramework();
  }catch(e){toast('保存失败：'+e.message);}
}

function toolLabel(name){
  const labels={
    web_search_enabled:'联网搜索',
    web_search_max_calls_per_turn:'每次回复最多搜索次数',
    web_search_max_calls_per_session:'每个会话最多搜索次数',
    web_search_max_results:'搜索结果条数',
    web_search_date_words:'搜索词日期替换词',
    web_search_summary_max_chars:'总结最大字数'
  };
  return labels[name]||name;
}
function toolFieldHtml(p){
  let html=`<div style="min-width:240px"><label>${esc(toolLabel(p.name))}</label>`;
  if(p.type==='int') html+=`<input type="number" step="1" min="${p.min??''}" max="${p.max??''}" data-tool-param="${esc(p.name)}" data-tool-type="int" value="${esc(p.value)}">`;
  else if(p.type==='double') html+=`<input type="number" step="any" min="${p.min??''}" max="${p.max??''}" data-tool-param="${esc(p.name)}" data-tool-type="double" value="${esc(p.value)}">`;
  else if(p.type==='list') html+=`<input data-tool-param="${esc(p.name)}" data-tool-type="list" value="${esc((p.value||[]).join(','))}">`;
  else html+=`<input data-tool-param="${esc(p.name)}" data-tool-type="string" value="${esc(p.value??'')}">`;
  html+=`<div class="hint">${esc(p.description)}${p.min!=null?`（${p.min}–${p.max}）`:''}</div></div>`;
  return html;
}
function renderToolHistorySection(){
  return `<div id="toolHistory" style="margin-top:18px;border-top:1px solid var(--line);padding-top:14px">
    <h3 style="font-size:13px;color:var(--accent);margin:0 0 6px">最近联网搜索</h3>
    <div class="hint" style="margin-top:0">
      每次模型触发联网搜索后，这里按列表显示查询词、结果条数、Token 消耗、耗时和状态，按时间从新到旧排列，每页 10 条。
      点「查看」可以看到完整过程：模型工具指令 → Search API 原始结果 → 独立总结子对话 → 写入主对话尾部的【联网搜索】摘要 → 最终回复。
      未调用搜索的轮次可在会话详情的「工具调用记录」里看到；旧版本的历史记录没有子对话与 Token 明细。
    </div>
    <div style="display:flex;gap:8px;align-items:center;margin:8px 0;flex-wrap:wrap">
      <button class="ghost" onclick="loadRecentToolCalls()">刷新</button>
      <button class="ghost" style="color:var(--err);border-color:rgba(239,95,95,.45)" onclick="clearToolHistory()">清除搜索历史</button>
      <span class="hint" id="toolCallsMeta" style="margin:0"></span>
    </div>
    <div id="recentToolCalls"><div class="hint">读取中…</div></div>
    <div id="toolCallsPager"></div>
  </div>`;
}
function renderToolCards(list){
  const box=document.getElementById('toolCards');
  if(!box) return;
  const tools=list.filter(p=>p.category==='工具');
  const bools=tools.filter(p=>p.type==='bool');
  if(!bools.length){box.innerHTML='<div class="card"><div class="hint">暂无可用工具</div></div>';return;}
  const used=new Set();
  let html='';
  bools.forEach(t=>{
    const prefix=t.name.replace(/_enabled$/,'');
    const related=tools.filter(p=>p.type!=='bool'&&(p.name===prefix||p.name.startsWith(prefix+'_')));
    related.forEach(p=>used.add(p.name));
    const label=toolLabel(t.name);
    html+=`<div class="card tool-card" data-tool-prefix="${esc(prefix)}">
      <h2>${esc(label)}</h2>
      <label style="display:flex;align-items:center;gap:6px;cursor:pointer;margin:0">
        <input type="checkbox" data-tool-param="${esc(t.name)}" data-tool-type="bool" ${t.value?'checked':''}> ${esc(label)}
      </label>
      <div class="hint" style="margin:4px 0 10px">${esc(t.description)}${t.breaksCache?'（切换会让当前会话在空闲后重建）':''}</div>
      ${related.length?`<div class="row" style="margin-top:8px">${related.map(toolFieldHtml).join('')}</div>`:''}
      <div style="display:flex;gap:8px;align-items:center;margin-top:12px;flex-wrap:wrap">
        <button class="primary" onclick="saveToolCard(this)">保存${esc(label)}设置</button>
        <span class="hint" data-tool-hint style="margin:0"></span>
      </div>
      ${prefix==='web_search'?renderToolHistorySection():''}
    </div>`;
  });
  const leftovers=tools.filter(p=>p.type!=='bool'&&!used.has(p.name));
  if(leftovers.length){
    html+=`<div class="card tool-card" data-tool-prefix="__other__">
      <h2>其他工具设置</h2>
      <div class="row" style="margin-top:8px">${leftovers.map(toolFieldHtml).join('')}</div>
      <div style="display:flex;gap:8px;align-items:center;margin-top:12px;flex-wrap:wrap">
        <button class="primary" onclick="saveToolCard(this)">保存其他工具设置</button>
        <span class="hint" data-tool-hint style="margin:0"></span>
      </div>
    </div>`;
  }
  box.innerHTML=html;
}
function paramFieldHtml(p){
  let html=`<div style="min-width:240px"><label>${esc(p.name)}${p.breaksCache?' <span class="tag">破坏缓存</span>':''}</label>`;
  if(p.type==='bool') html+=`<input type="checkbox" data-param="${esc(p.name)}" ${p.value?'checked':''}>`;
  else if(p.type==='int') html+=`<input type="number" step="1" min="${p.min??''}" max="${p.max??''}" data-param="${esc(p.name)}" value="${esc(p.value)}">`;
  else if(p.type==='double') html+=`<input type="number" step="any" min="${p.min??''}" max="${p.max??''}" data-param="${esc(p.name)}" value="${esc(p.value)}">`;
  else if(p.choices&&p.choices.length) html+=`<select data-param="${esc(p.name)}">${p.choices.map(c=>`<option ${c===p.value?'selected':''}>${esc(c)}</option>`).join('')}</select>`;
  else if(p.type==='list') html+=`<input data-param="${esc(p.name)}" value="${esc((p.value||[]).join(','))}">`;
  else if(p.name==='image_ds_prompt') html+=`<textarea data-param="${esc(p.name)}" rows="2" placeholder="空=内置提示词；可用 {max_chars} 占位符">${esc(p.value||'')}</textarea>`;
  else html+=`<input data-param="${esc(p.name)}" value="${esc(p.value??'')}">`;
  html+=`<div class="hint">${esc(p.description)}${p.min!=null?`（${p.min}–${p.max}）`:''}</div></div>`;
  return html;
}

function collectParamValues(rootSelector){
  const values={};
  document.querySelectorAll(rootSelector+' [data-param]').forEach(el=>{
    const name=el.dataset.param;
    if(el.type==='checkbox') values[name]=el.checked;
    else if(el.tagName==='SELECT') values[name]=el.value;
    else {
      const spec=params.find(p=>p.name===name);
      if(spec&&(spec.type==='int'||spec.type==='double')) values[name]=Number(el.value);
      else if(spec&&spec.type==='list') values[name]=el.value.split(/[,，;；]/).map(s=>s.trim()).filter(Boolean);
      else values[name]=el.value;
    }
  });
  return values;
}

function renderVisionParamForm(){
  const box=document.getElementById('visionParams');
  if(!box) return;
  const list=params.filter(p=>p.category==='图片识别');
  if(!list.length){box.innerHTML='<div class="hint">没有图片识别参数</div>';return;}
  box.innerHTML=`<div class="row">${list.map(paramFieldHtml).join('')}</div>`;
}

async function loadVisionParams(){
  try{
    params = await api('/api/params');
    renderVisionParamForm();
  }catch(e){
    const box=document.getElementById('visionParams');
    if(box) box.innerHTML='<div class="hint" style="color:var(--err)">识图设置读取失败：'+esc(e.message)+'</div>';
  }
}

async function saveVisionParams(){
  const hint=document.getElementById('visionParamsHint');
  if(hint) hint.textContent='保存中…';
  const values=collectParamValues('#visionParams');
  try{
    const r=await api('/api/params',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(values)});
    toast('识图设置已保存' + ((r.warnings&&r.warnings.length)?('，'+r.warnings.length+' 条告警'):''));
    if(hint) hint.textContent='已保存' + ((r.warnings&&r.warnings.length)?`（${r.warnings.length} 条配置告警）`:'');
    await refreshVision();
    await loadPromptFramework();
  }catch(e){
    if(hint) hint.textContent='保存失败：'+e.message;
    toast('保存失败：'+e.message);
  }
}

async function loadParams(){
  params = await api('/api/params');
  renderToolCards(params);
  renderVisionParamForm();
  const box=document.getElementById('params'); box.innerHTML='';
  const groups={};
  // 工具在「工具」卡片、图片识别在「识图」页、表情包在「表情包」页各自管理，调参页不再重复渲染。
  const moved=new Set(['工具','表情包','图片识别']);
  params.forEach(p=>{if(moved.has(p.category))return;(groups[p.category]=groups[p.category]||[]).push(p)});
  for(const [cat,list] of Object.entries(groups)){
    let html=`<h3 style="font-size:13px;color:var(--accent);margin:16px 0 6px">${esc(cat)}</h3><div class="row">`;
    list.forEach(p=>{ html+=paramFieldHtml(p); });
    box.innerHTML+=html+'</div>';
  }
}

async function saveParams(){
  const values=collectParamValues('#params');
  try{
    const r=await api('/api/params',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(values)});
    toast('参数已保存' + ((r.warnings&&r.warnings.length)?('，'+r.warnings.length+' 条告警'):''));
    await loadParams();
    await loadPromptFramework();
  }catch(e){toast('保存失败：'+e.message);}
}

function setToolCardHint(prefix,text,isErr){
  const card=Array.from(document.querySelectorAll('#toolCards .tool-card')).find(c=>c.dataset.toolPrefix===prefix);
  const hint=card?card.querySelector('[data-tool-hint]'):null;
  if(hint){hint.textContent=text;hint.style.color=isErr?'var(--err)':'';}
}

async function saveToolCard(btn){
  const card=btn.closest('.tool-card');
  if(!card) return;
  const prefix=card.dataset.toolPrefix;
  const values={};
  card.querySelectorAll('[data-tool-param]').forEach(el=>{
    const type=el.dataset.toolType;
    values[el.dataset.toolParam]=type==='bool'?el.checked
      :(type==='int'||type==='double'?Number(el.value)
        :(type==='list'?el.value.split(/[,，;；]/).map(s=>s.trim()).filter(Boolean):el.value));
  });
  const hints=card.querySelectorAll('[data-tool-hint]');
  hints.forEach(h=>h.textContent='保存中…');
  btn.disabled=true;
  try{
    const r=await api('/api/params',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(values)});
    const warn=(r.warnings&&r.warnings.length)?`（${r.warnings.length} 条配置告警）`:'';
    toast('工具设置已保存'+((r.warnings&&r.warnings.length)?('，'+r.warnings.length+' 条告警'):''));
    await loadParams();
    await loadRecentToolCalls();
    await loadPromptFramework();
    setToolCardHint(prefix,'已保存'+warn,false);
  }catch(e){
    btn.disabled=false;
    hints.forEach(h=>{h.textContent='保存失败：'+e.message;h.style.color='var(--err)';});
    toast('保存失败：'+e.message);
  }
}

async function loadToolsTab(){
  try{
    await loadParams();
    await loadRecentToolCalls();
  }catch(e){
    const box=document.getElementById('toolCards');
    if(box) box.innerHTML='<div class="card"><div class="hint" style="color:var(--err)">读取工具设置失败：'+esc(e.message)+'</div></div>';
  }
}

// ---------------------------------------------------------------- 总结提示词（只读，实际内容）
async function loadSummaryPrompt(){
  const box=document.getElementById('summaryPromptView');
  const meta=document.getElementById('summaryPromptMeta');
  if(!box) return;
  box.textContent='生成中…';
  try{
    const r=await api('/api/summary-prompt');
    box.textContent=r.instruction||'';
    meta.textContent=`心情：${r.moodEnabled?'开':'关'} · 成长记忆：${r.growthEnabled?'开':'关'} · 按当前状态实时生成`;
  }catch(e){
    box.textContent='读取失败：'+e.message;
    meta.textContent='';
  }
}

// ---------------------------------------------------------------- 提示词框架（调参用）
async function loadPromptFramework(){
  const body=document.getElementById('previewBody');
  if(!body) return;
  body.innerHTML='<div class="hint">生成中…</div>';
  try{
    const f=await api('/api/prompt-framework');
    renderPromptFramework(f);
  }catch(e){
    body.innerHTML='<div class="hint" style="color:var(--err)">框架读取失败：'+esc(e.message)+'</div>';
  }
}

function renderPreviewMessages(messages){
  return (messages||[]).map(m=>`<div class="conv">
    <div class="conv-head">
      <span class="role ${esc(m.role)}">${esc(m.role)}</span>
      <span style="flex:1"></span>
      <span>≈${fmtNum(m.tokens)} token</span>
    </div>
    <div class="conv-body" style="max-height:320px">${esc(m.content)}</div>
  </div>`).join('');
}

function renderPromptFramework(f){
  const cold=f.coldStart||[];
  const sum=f.summary||[];

  let html=`<div class="meta">
    <span><b>模型</b> ${esc(f.model)}</span>
    <span><b>回复上限</b> ${f.replyLength} 字</span>
    <span><b>结构</b> system → user → 总结请求</span>
  </div>`;

  html+=`<h3 class="preview-title">① 冷启动第一轮（结构）</h3>`;
  html+=renderPreviewMessages(cold);
  html+=`<div class="hint">这是骨架：&lt;名字&gt;、&lt;时间&gt;、&lt;本轮消息&gt; 等运行时会替换成真实内容；
    前缀区是缓存命中区，动态尾部每次请求重算。</div>`;

  html+=`<h3 class="preview-title">② 会话结束时的总结请求（结构）</h3>`;
  html+=renderPreviewMessages(sum);
  html+=`<div class="hint">总结触发条件：空闲超时 / 轮次上限 / 历史 token 上限 / 破坏缓存的参数变更 / 手动重建；
    进程重启后未结束且有回合的会话会补一次，空会话不总结。</div>`;

  document.getElementById('previewBody').innerHTML=html;
}

// ---------------------------------------------------------------- 规则块（单独编辑）
async function loadRules(){
  const box=document.getElementById('rulesText');
  const hint=document.getElementById('rulesHint');
  try{
    const r=await api('/api/rules');
    box.value=r.text||'';
    hint.textContent = r.isDefault ? '当前：内置默认' : '当前：自定义';
  }catch(e){
    hint.textContent='读取失败：'+e.message;
  }
}

async function saveRules(){
  const hint=document.getElementById('rulesHint');
  hint.textContent='保存中…';
  try{
    const r=await api('/api/rules',{
      method:'POST',headers:{'Content-Type':'application/json'},
      body:JSON.stringify({text:document.getElementById('rulesText').value})
    });
    document.getElementById('rulesText').value=r.text||'';
    hint.textContent = r.isDefault ? '已保存：使用内置默认' : '已保存：自定义规则';
    toast('规则已保存；当前会话空闲后重建');
    await loadPromptFramework();
    await loadConfig();
  }catch(e){
    hint.textContent='保存失败：'+e.message;
  }
}

async function resetRules(){
  if(!confirm('恢复默认规则？当前自定义内容会被清空。')) return;
  const hint=document.getElementById('rulesHint');
  hint.textContent='恢复中…';
  try{
    const r=await api('/api/rules',{
      method:'POST',headers:{'Content-Type':'application/json'},
      body:JSON.stringify({reset:true})
    });
    document.getElementById('rulesText').value=r.text||'';
    hint.textContent='已恢复默认';
    toast('已恢复默认规则');
    await loadPromptFramework();
    await loadConfig();
  }catch(e){
    hint.textContent='恢复失败：'+e.message;
  }
}

// ---------------------------------------------------------------- 立场模块
let stanceState=null;

async function loadStance(){
  const sel=document.getElementById('stanceMode');
  const hint=document.getElementById('stanceHint');
  try{
    stanceState=await api('/api/stance');
    sel.innerHTML='';
    (stanceState.presets||[]).forEach(p=>{
      const opt=document.createElement('option');
      opt.value=p.id; opt.textContent=p.name+' — '+p.description;
      sel.appendChild(opt);
    });
    const custom=document.createElement('option');
    custom.value='custom'; custom.textContent='自定义 — 自己写立场文本';
    sel.appendChild(custom);
    sel.value=stanceState.mode||'balanced';
    if(!sel.value) sel.value='balanced';
    document.getElementById('stanceEnabled').checked=!!stanceState.enabled;
    renderStance();
  }catch(e){
    hint.textContent='读取失败：'+e.message;
  }
}

function renderStance(){
  if(!stanceState) return;
  const enabled=document.getElementById('stanceEnabled').checked;
  const mode=document.getElementById('stanceMode').value||'balanced';
  const ta=document.getElementById('stanceText');
  const preset=(stanceState.presets||[]).find(p=>p.id===mode);
  stanceState.enabled=enabled; stanceState.mode=mode;
  document.getElementById('stanceMode').disabled=!enabled;
  ta.readOnly = !(enabled && mode==='custom');
  if(mode==='custom'){
    ta.value=stanceState.customText||'';
    document.getElementById('stanceDesc').textContent='自定义文本会原样进入提示词；不要写与基本安全底线冲突的内容。';
    document.getElementById('stanceEditHint').textContent='当前为自定义，可直接编辑。';
  }else{
    ta.value=preset?(preset.text||''):'';
    document.getElementById('stanceDesc').textContent=preset?preset.description:'';
    document.getElementById('stanceEditHint').textContent='内置版本只读；要修改请选择“自定义”。';
  }
  document.getElementById('stanceHint').textContent = enabled ? '' : '已停用：不进入提示词，也不参与总结。';
}

function onStanceToggle(){
  if(!stanceState) return;
  if(stanceState.mode==='custom'){
    stanceState.customText=document.getElementById('stanceText').value;
  }
  renderStance();
}

function onStanceModeChange(){
  if(!stanceState) return;
  if(stanceState.mode==='custom'){
    stanceState.customText=document.getElementById('stanceText').value;
  }
  stanceState.mode=document.getElementById('stanceMode').value;
  renderStance();
}

async function saveStance(){
  if(!stanceState) return;
  const enabled=document.getElementById('stanceEnabled').checked;
  const mode=document.getElementById('stanceMode').value;
  if(stanceState.mode==='custom') stanceState.customText=document.getElementById('stanceText').value;
  const custom=stanceState.customText||'';
  if(enabled && mode==='custom' && !custom.trim()){toast('自定义立场不能为空');return;}
  const hint=document.getElementById('stanceHint');
  hint.textContent='保存中…';
  try{
    const r=await api('/api/stance',{
      method:'POST',headers:{'Content-Type':'application/json'},
      body:JSON.stringify({enabled,mode,customText:custom})
    });
    stanceState=r.stance;
    document.getElementById('stanceEnabled').checked=!!stanceState.enabled;
    document.getElementById('stanceMode').value=stanceState.mode||'balanced';
    renderStance();
    hint.textContent=stanceState.enabled?'已保存；当前会话空闲后重建':'已保存：当前停用';
    toast('立场已保存');
    await loadPromptFramework(); await loadConfig();
  }catch(e){hint.textContent='保存失败：'+e.message;}
}

async function resetStance(){
  if(!confirm('恢复默认立场（平衡）并启用？自定义文本会被清空。')) return;
  try{
    await api('/api/stance',{
      method:'POST',headers:{'Content-Type':'application/json'},
      body:JSON.stringify({enabled:true,mode:'balanced',customText:''})
    });
    await loadStance();
    toast('已恢复默认立场');
    await loadPromptFramework(); await loadConfig();
  }catch(e){toast('恢复失败：'+e.message);}
}

// ---------------------------------------------------------------- 全局心情 / 成长记忆
let mindState=null;

async function loadMind(){
  try{
    renderMind(await api('/api/mind'));
  }catch(e){
    document.getElementById('mindHint').textContent='读取失败：'+e.message;
  }
}

function renderMind(r){
  mindState=r;
  document.getElementById('moodEnabled').checked=!!r.moodEnabled;
  document.getElementById('moodHint').textContent = r.moodEnabled
    ? '已启用：会话开始时读取快照，总结时更新。'
    : '已停用：保留原值；不进入提示词，也不参与总结。';
  document.getElementById('moodValue').textContent = r.mood==='普通' ? '普通' : `${r.mood}（${r.intensity}）`;
  document.getElementById('moodAt').textContent = r.moodAt ? '记录于 '+fmtTime(r.moodAt) : '';
  document.getElementById('moodGuidance').textContent = r.moodGuidance||'';
}

async function saveMindSettings(){
  const hint=document.getElementById('mindHint');
  hint.textContent='保存中…';
  try{
    const r=await api('/api/mind/settings',{
      method:'POST',headers:{'Content-Type':'application/json'},
      body:JSON.stringify({
        moodEnabled:document.getElementById('moodEnabled').checked
      })
    });
    renderMind(r.mind);
    hint.textContent='已保存；当前会话空闲后重建';
    toast('心情开关已保存');
    await loadPromptFramework();
    await loadSummaryPrompt();
  }catch(e){hint.textContent='保存失败：'+e.message;}
}

async function clearMind(target){
  if(!confirm('把全局心情重置为普通？')) return;
  try{
    const r=await api('/api/mind/clear',{
      method:'POST',headers:{'Content-Type':'application/json'},
      body:JSON.stringify({target})
    });
    renderMind(r.mind);
    toast('已重置为普通');
    await loadPromptFramework();
    await loadSummaryPrompt();
  }catch(e){toast('操作失败：'+e.message);}
}

let growthState=null;

async function loadGrowth(){
  try{
    renderGrowth(await api('/api/growth'));
  }catch(e){
    document.getElementById('growthHint').textContent='读取失败：'+e.message;
  }
}

function growthTraitHtml(t){
  const active = t.status!=='retired';
  const evidence = (t.evidence||[]).map(e=>`<div>“${esc(e.quote)}” <span class="hint">${esc(fmtTime(e.at))}</span></div>`).join('');
  const evidenceBlock = evidence
    ? `<details style="margin-top:4px"><summary class="hint" style="cursor:pointer">证据原文 (${t.evidence.length})</summary><div class="hint">${evidence}</div></details>`
    : '';
  const buttons = active
    ? `<button class="ghost" style="padding:2px 8px" onclick="pinGrowth(${t.id}, ${!t.pinned})">${t.pinned?'取消钉选':'钉选'}</button>
       <button class="ghost" style="padding:2px 8px" onclick="editGrowth(${t.id})">修改</button>
       <button class="ghost" style="padding:2px 8px" onclick="retireGrowth(${t.id})">归档</button>`
    : '';
  return `<div style="border:1px solid var(--line);border-radius:7px;padding:8px 10px;margin-bottom:6px">
    <div><b>T${t.id}</b> <span class="hint">${esc(t.categoryLabel)} · ${esc(t.statusLabel)} · 出现 ${t.distinctSessions}/${growthState.stableSessions} 个会话${t.pinned?' · 已钉选':''}</span></div>
    <div style="margin-top:4px">${esc(t.text)}</div>
    <div class="hint">首次 ${esc(fmtTime(t.firstSeenAt))} · 最近 ${esc(fmtTime(t.lastSeenAt))}</div>
    ${evidenceBlock}
    <div style="margin-top:6px;display:flex;gap:6px;flex-wrap:wrap">${buttons}</div>
  </div>`;
}

function renderGrowth(g){
  growthState=g;
  document.getElementById('growthEnabled').checked=!!g.enabled;
  document.getElementById('growthDirection').value=g.direction||'';
  const numberFields=[
    ['growthEmergingSessions','emergingSessions'],
    ['growthStableSessions','stableSessions'],
    ['growthMaxActiveTraits','maxActiveTraits'],
    ['growthMaxStableTraits','maxStableTraits'],
    ['growthMaxStableChars','maxStableChars'],
    ['growthMaxObservations','maxObservationsPerSummary'],
    ['growthActiveDecayDays','activeDecayDays'],
    ['growthStableDecayDays','stableDecayDays'],
    ['growthMaxTextChars','maxTextChars'],
    ['growthMaxQuoteChars','maxQuoteChars']
  ];
  for(const [id,key] of numberFields){
    document.getElementById(id).value=g[key]??'';
  }
  document.getElementById('growthHint').textContent = g.enabled
    ? '已启用：只收集本会话机器人真实回复中的表现作为证据。'
    : '已停用：保留已有条目，不进入提示词，也不收集新的成长观察。';
  document.getElementById('growthStats').textContent =
    `稳定 ${g.stableCount}/${g.maxStableTraits} 条，${g.stableChars}/${g.maxStableChars} 字；形成中门槛 ≥${g.emergingSessions} 个不同会话，稳定门槛 ≥${g.stableSessions} 个不同会话；观察/形成中 ${g.activeDecayDays} 天无新证据归档，稳定 ${g.stableDecayDays} 天无新证据降级；每次总结最多保留 ${g.maxObservationsPerSummary} 条观察。`;
  const order={stable:0,emerging:1,candidate:2,retired:3};
  const traits=(g.traits||[]).slice().sort((a,b)=>(order[a.status]-order[b.status])||(a.id-b.id));
  document.getElementById('growthTraits').innerHTML = traits.length
    ? traits.map(growthTraitHtml).join('')
    : '<div class="hint">（暂无成长条目；在会话结束总结时会开始观察。）</div>';
  const history=(g.history||[]).map(h=>
    `<div>T${h.traitId??'—'} · ${esc(h.actionLabel)} · ${esc(h.before??'—')} → ${esc(h.after??'—')} · ${esc(fmtTime(h.at))}</div>`).join('');
  document.getElementById('growthHistory').innerHTML = history || '<div>（暂无变化记录）</div>';
}

async function saveGrowthSettings(){
  const hint=document.getElementById('growthActionHint');
  hint.textContent='保存中…';
  try{
    const r=await api('/api/growth/settings',{
      method:'POST',headers:{'Content-Type':'application/json'},
      body:JSON.stringify({
        enabled:document.getElementById('growthEnabled').checked,
        direction:document.getElementById('growthDirection').value,
        emergingSessions:Number(document.getElementById('growthEmergingSessions').value),
        stableSessions:Number(document.getElementById('growthStableSessions').value),
        maxActiveTraits:Number(document.getElementById('growthMaxActiveTraits').value),
        maxStableTraits:Number(document.getElementById('growthMaxStableTraits').value),
        maxStableChars:Number(document.getElementById('growthMaxStableChars').value),
        stableDecayDays:Number(document.getElementById('growthStableDecayDays').value),
        activeDecayDays:Number(document.getElementById('growthActiveDecayDays').value),
        maxObservationsPerSummary:Number(document.getElementById('growthMaxObservations').value),
        maxTextChars:Number(document.getElementById('growthMaxTextChars').value),
        maxQuoteChars:Number(document.getElementById('growthMaxQuoteChars').value)
      })
    });
    renderGrowth(r.growth);
    hint.textContent='已保存';
    toast('成长设置已保存');
    await loadPromptFramework();
    await loadSummaryPrompt();
  }catch(e){hint.textContent='保存失败：'+e.message;}
}

async function growthAction(path, body, okMsg){
  const hint=document.getElementById('growthActionHint');
  hint.textContent='处理中…';
  try{
    const r=await api(path,{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)});
    renderGrowth(r.growth);
    hint.textContent=okMsg;
    toast(okMsg);
    await loadPromptFramework();
    await loadSummaryPrompt();
  }catch(e){
    hint.textContent='操作失败：'+e.message;
    toast('操作失败：'+e.message);
  }
}

async function pinGrowth(id, pinned){
  await growthAction('/api/growth/pin',{id,pinned}, pinned?'已钉选':'已取消钉选');
}

async function editGrowth(id){
  const t=(growthState?.traits||[]).find(x=>x.id===id);
  const max=growthState?.maxTextChars||40;
  const text=prompt(`修改成长条目（2–${max} 字）：`, t?t.text:'');
  if(text===null) return;
  await growthAction('/api/growth/edit',{id,text},'已修改');
}

async function retireGrowth(id){
  if(!confirm('归档这条成长条目？归档后不再进入提示词，历史仍保留。')) return;
  await growthAction('/api/growth/retire',{id},'已归档');
}

async function clearGrowthMemory(){
  if(!confirm('清空全部成长记忆（条目、证据和历史）？此操作不可恢复。')) return;
  await growthAction('/api/growth/clear',{},'已清空成长记忆');
}

// ---------------------------------------------------------------- 分页（人物 / 事件 / 表情包命中）
const PAGE_SIZE_OPTIONS=[10,20,50,100];
const paged={persons:{page:1,size:20,total:0},events:{page:1,size:20,total:0},sticker:{page:1,size:20,total:0},visionCache:{page:1,size:20,total:0},visionLog:{page:1,size:20,total:0}};
const PAGE_LOADERS={persons:()=>loadPersons(),events:()=>loadEvents(),sticker:()=>loadStickerLog(),visionCache:()=>loadVisionCache(),visionLog:()=>loadVisionLog()};

function initPaged(){
  Object.keys(paged).forEach(k=>{
    const saved=+(localStorage.getItem('pageSize.'+k)||20);
    paged[k].size=PAGE_SIZE_OPTIONS.includes(saved)?saved:20;
  });
}

function pageCount(key){return Math.max(1,Math.ceil(paged[key].total/paged[key].size));}

function gotoPage(key,page){
  paged[key].page=Math.min(Math.max(1,page),pageCount(key));
  PAGE_LOADERS[key]();
}

function changePageSize(key,value){
  const size=+value;
  paged[key].size=PAGE_SIZE_OPTIONS.includes(size)?size:20;
  paged[key].page=1;
  try{localStorage.setItem('pageSize.'+key,paged[key].size);}catch(e){}
  PAGE_LOADERS[key]();
}

function renderPager(key,hostId){
  const st=paged[key];
  const pages=pageCount(key);
  const nums=[];
  const add=p=>{if(p>=1&&p<=pages&&!nums.includes(p))nums.push(p);};
  add(1);
  for(let p=Math.max(2,st.page-2);p<=Math.min(pages-1,st.page+2);p++)add(p);
  add(pages);
  nums.sort((a,b)=>a-b);

  let html=`<div class="pager">
    <span>共 ${st.total} 条</span>
    <span>每页 <select onchange="changePageSize('${key}',this.value)">${PAGE_SIZE_OPTIONS.map(n=>`<option ${n===st.size?'selected':''}>${n}</option>`).join('')}</select> 条</span>
    <span class="grow"></span>
    <button ${st.page<=1?'disabled':''} onclick="gotoPage('${key}',${st.page-1})">‹ 上一页</button>`;
  let previous=0;
  nums.forEach(p=>{
    if(previous && p-previous>1) html+='<span>…</span>';
    html+=`<button class="${p===st.page?'current':''}" onclick="gotoPage('${key}',${p})">${p}</button>`;
    previous=p;
  });
  html+=`<button ${st.page>=pages?'disabled':''} onclick="gotoPage('${key}',${st.page+1})">下一页 ›</button></div>`;
  document.getElementById(hostId).innerHTML=html;
}

// 最新的在前：人物按最近更新、事件与表情包命中按 id 倒序。
async function loadPersons(){
  const st=paged.persons;
  const r=await api(`/api/persons?page=${st.page}&pageSize=${st.size}`);
  st.page=r.page; st.total=r.total;
  const tb=document.getElementById('persons'); tb.innerHTML='';
  (r.items||[]).forEach(p=>{
    tb.innerHTML+=`<tr><td>${esc(p.name)||'—'}</td><td>${esc(p.personality)||'—'}</td><td>${esc(p.evaluation)||'—'}</td><td>${esc(p.memoryText)||'—'}</td><td>${p.msgCount}</td>
    <td><button class="ghost" style="padding:2px 8px" onclick="forget(${p.key})">忘记</button></td></tr>`;
  });
  if(!(r.items||[]).length) tb.innerHTML='<tr><td colspan="6" style="color:var(--dim)">还没有人物记忆</td></tr>';
  renderPager('persons','personsPager');
}

async function loadEvents(){
  const q=document.getElementById('eventQuery').value||'';
  const st=paged.events;
  const r=await api(`/api/events?q=${encodeURIComponent(q)}&page=${st.page}&pageSize=${st.size}`);
  st.page=r.page; st.total=r.total;
  const tb=document.getElementById('events'); tb.innerHTML='';
  (r.items||[]).forEach(e=>{
    const important=e.kind==='important';
    const action=important
      ? `<button class="ghost" style="padding:2px 8px" onclick="setEventKind(${e.id},'${e.source}','trivia')">设为琐事</button>`
      : `<button class="ghost" style="padding:2px 8px" onclick="setEventKind(${e.id},'${e.source}','important')">${e.status==='archived'?'恢复并设为重要':'设为重要'}</button>`;
    tb.innerHTML+=`<tr><td>${esc(e.timeText)||'—'}</td><td>${esc(e.detail)}</td><td><span class="tag ${important?'ok':''}">${important?'重要':'琐事'}</span></td><td>${e.status}</td><td>${e.injectedCount}</td><td>${action}</td></tr>`;
  });
  if(!(r.items||[]).length) tb.innerHTML='<tr><td colspan="6" style="color:var(--dim)">没有事件</td></tr>';
  renderPager('events','eventsPager');
}

function searchEvents(){paged.events.page=1;loadEvents();}

async function setEventKind(id,source,kind){
  const label=kind==='important'?'重要（不自动归档）':'琐事（按归档天数到期处理）';
  if(!confirm(`确定把这条事件设为${label}？`)) return;
  try{
    await api('/api/events/kind',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({id,source,kind})});
    toast(kind==='important'?'已设为重要':'已设为琐事');
    await loadEvents(); await loadStatus();
  }catch(e){toast('修改失败：'+e.message);}
}

async function forget(key){
  if(!confirm('删除这个人的全部记忆？开启合并时会同时删除两边同名档案和关联。')) return;
  try{
    await api('/api/memory/forget',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({key})});
    toast('已删除');
  }catch(e){toast('删除失败：'+e.message);}
  loadPersons(); loadEvents(); loadStatus();
}

async function rollback(){
  const batchId=document.getElementById('batchId').value.trim();
  if(!batchId) return;
  try{const r=await api('/api/memory/rollback',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({batchId})});
    toast('已回滚 '+r.reverted+' 条');
    loadPersons();loadEvents();}catch(e){toast('回滚失败：'+e.message);}
}

// ---------------------------------------------------------------- 会话详情（API 侧 messages）
let openSessionId = null;
const toolRowCache = new Map();
const toolHistory = {page:1, size:10, total:0};

const ROLE_TEXT = {system:'system · 前缀区', user:'user', assistant:'assistant'};
const TURN_KIND_TEXT = {history:'历史', dynamic_tail:'动态尾部', ambient:'旁听群聊', summary_prompt:'总结指令'};
const LIVE_TEXT = {idle:'空闲', active:'激活', summarizing:'总结中', closed:'已结束'};
const END_TEXT = {timeout:'空闲超时', cap:'轮次/长度到顶', drift:'参数漂移', error:'错误', manual:'人工触发', none:''};

async function openSession(sessionId){
  if(!sessionId){ toast('这个会话还没有真正开始'); return; }
  openSessionId = sessionId;
  document.getElementById('sessionModal').classList.add('open');
  document.getElementById('sessionTitle').textContent = '会话 ' + short(sessionId);
  document.getElementById('sessionBody').innerHTML = '<div class="hint">读取中…</div>';
  await refreshSession();
}

async function refreshSession(){
  if(!openSessionId) return;
  try{
    const v = await api('/api/session?sessionId='+encodeURIComponent(openSessionId));
    renderSession(v);
  }catch(e){
    document.getElementById('sessionBody').innerHTML =
      '<div class="hint" style="color:var(--err)">读取失败：'+esc(e.message)+'</div>';
  }
}

function closeSession(){
  document.getElementById('sessionModal').classList.remove('open');
  openSessionId = null;
}

function renderSession(v){
  const stateText = v.liveState ? (LIVE_TEXT[v.liveState]||v.liveState)
    : (v.state==='active' ? '未结束' : (v.state==='closed' ? '已结束' : v.state));
  const endText = (v.state==='closed' && v.endReason && v.endReason!=='none')
    ? '（'+(END_TEXT[v.endReason]||v.endReason)+'）' : '';

  document.getElementById('sessionTitle').textContent =
    '会话 ' + short(v.sessionId) + ' · ' + (v.chatName || v.chatId);
  document.getElementById('sessionDot').className =
    'dot ' + ((v.liveState==='active'||v.state==='active') ? 'on' : '');

  let html = `<div class="hint" style="margin-bottom:10px">
    这是发给 API 的 <code>messages</code> 结构：<code>system</code> 是会话内逐字节冻结的前缀区，
    <code>user</code> 是本轮动态尾部，<code>assistant</code> 是机器人回复。模型看不到没有出现在这里的群聊。
  </div>
  <div class="meta">
    <span><b>会话</b> <code>${esc(v.sessionId)}</code></span>
    <span><b>聊天</b> ${esc(v.chatName||v.chatId)} <code style="font-size:11px">${esc(v.chatId)}</code></span>
    <span><b>状态</b> ${esc(stateText)}${esc(endText)}</span>
    <span><b>轮次</b> ${v.turnCount}</span>
    <span><b>开始</b> ${fmtUnix(v.startedAt)}</span>
    <span><b>结束</b> ${v.endedAt ? fmtUnix(v.endedAt) : '—'}</span>
  </div>
  <div class="meta">
    <span><b>前缀</b> ≈${fmtNum(v.prefixTokens)} token</span>
    <span><b>前缀哈希</b> <code>${esc(v.prefixHash||'—')}</code></span>
    <span><b>工具节</b> ${v.hasToolSection ? '<span class="tag ok">已包含</span>' : '<span class="tag">未包含</span>'}</span>
    <span><b>累计用量</b> in ${fmtNum(v.tokenIn)} · cached ${fmtNum(v.tokenCached)} · out ${fmtNum(v.tokenOut)}</span>
  </div>`;

  if(v.liveSessionId && v.liveSessionId!==v.sessionId){
    html += `<div class="hint" style="margin-bottom:10px;color:var(--warn)">
      当前聊天有更新的会话：<button class="ghost" style="padding:2px 8px" onclick="openSession('${esc(v.liveSessionId)}')">打开最新会话 · ${esc(short(v.liveSessionId))}</button>
      本窗口正在查看旧会话 ${esc(short(v.sessionId))}；旧会话的冻结前缀不会随着之后的工具开关变化。
    </div>`;
  }

  html += `<details class="conv" open>
    <summary class="conv-head"><span class="role system">system</span>
      <span>前缀区（会话内逐字节冻结，命中缓存的部分）</span>
      <span class="tag">≈${fmtNum(v.prefixTokens)} token</span></summary>
    <div class="conv-body">${esc(v.prefixText || '（前缀还没有生成）')}</div>
  </details>`;

  (v.turns||[]).forEach(t=>{
    const kindLabel = t.role==='assistant' ? '回复' : (TURN_KIND_TEXT[t.kind]||t.kind);
    html += `<div class="conv">
      <div class="conv-head">
        <span class="role ${esc(t.role)}">${esc(t.role)}</span>
        <span class="tag">${esc(kindLabel)}</span>
        <span class="tag">#${t.seq}</span>
        <span style="flex:1"></span>
        <span>≈${fmtNum(t.tokens)} token</span>
      </div>
      <div class="conv-body">${esc(t.content)}</div>
    </div>`;
  });
  if(!(v.turns||[]).length){
    html += '<div class="hint">这个会话还没有成功发出过请求，所以只有前缀，没有对话历史。</div>';
  }

  const toolCalls = v.toolCalls || [];
  html += `<h3 style="font-size:13px;color:var(--accent);margin:18px 0 6px">工具调用记录</h3>`;
  if(toolCalls.length){
    toolCalls.forEach(r=>toolRowCache.set(r.id,r));
    html += '<table><thead><tr><th>时间</th><th>状态</th><th>查询词 / 说明</th><th>Token（入/出）</th><th></th></tr></thead><tbody>';
    toolCalls.forEach(r=>{
      const st=TOOL_STATUS_TEXT[r.status]||[r.status||'未知',''];
      const label=r.status==='not_called'?'模型没有调用工具'
        :(r.status==='invalid'?'工具格式错误'
          :`${r.attempt>1?'第'+r.attempt+'次 · ':''}${esc(r.query||r.command||'—')}`);
      const u=toolUsageSummary(r);
      html += `<tr class="clickable" onclick="openToolDetail(${r.id})">
        <td>${fmtUnix(r.createdAt)}</td>
        <td><span class="tag ${st[1]}">${esc(st[0])}</span></td>
        <td>${label}</td>
        <td>${u?`入 ${fmtNum(u.prompt)} / 出 ${fmtNum(u.completion)}`:'—'}</td>
        <td><button class="ghost" style="padding:2px 8px">查看</button></td></tr>`;
    });
    html += '</tbody></table>';
  } else if(!v.hasToolSection){
    html += '<div class="hint">这个会话的冻结前缀里没有【工具集】：它是在开启联网搜索之前创建的，或当前会话未启用工具。</div>';
  } else {
    html += '<div class="hint">本会话没有工具调用记录（可能是模型每一轮都没有选择联网，或这个历史会话发生在工具记录功能上线之前）。</div>';
  }

  if(v.summary){
    html += renderSessionSummary(v.summary);
  } else if(v.state==='closed'){
    html += `<div class="hint" style="margin-top:14px">
      这个会话没有留下总结记录：可能是旧版本结束的会话，或总结请求失败后没有再重试。
      从本版本起，会话结束时的总结原文与入库结果都会记在这里。</div>`;
  }

  if((v.requests||[]).length){
    html += `<h3 style="font-size:13px;color:var(--accent);margin:18px 0 6px">最近调用（request_log）</h3>
      <table><thead><tr><th>时间</th><th>类型</th><th>模型</th><th>prompt</th><th>命中 / 未命中</th><th>输出</th><th>延迟</th><th>状态</th></tr></thead><tbody>`;
    (v.requests||[]).forEach(r=>{
      const status = r.errorCode
        ? `<span class="tag err">${esc(r.errorCode)}</span>`
        : (r.kind==='summary'
            ? (r.parseOk ? '<span class="tag ok">总结已解析</span>' : '<span class="tag warn">总结未解析</span>')
            : (r.sendConfirmed ? '<span class="tag ok">已确认</span>' : '<span class="tag warn">未确认</span>'));
      html += `<tr><td>${fmtUnix(r.sentAt)}</td><td>${esc(r.kind)}</td><td>${esc(r.model)}</td>
        <td>${fmtNum(r.promptTokens)}</td><td>${fmtNum(r.cacheHitTokens)} / ${fmtNum(r.cacheMissTokens)}</td>
        <td>${fmtNum(r.completionTokens)}</td><td>${r.latencyMs==null?'—':r.latencyMs+'ms'}</td>
        <td>${status}</td></tr>`;
    });
    html += '</tbody></table>';
  }

  document.getElementById('sessionBody').innerHTML = html;
}

const TOOL_STATUS_TEXT = {
  success: ['联网搜索成功', 'ok'],
  empty: ['联网搜索无结果', 'warn'],
  failed: ['联网搜索失败', 'err'],
  summary_failed: ['摘要总结失败', 'err'],
  limit_exceeded: ['达到搜索次数上限', 'err'],
  not_called: ['本轮未调用工具', ''],
  invalid: ['工具格式错误', 'err']
};

function safeHttpUrl(value){
  if(!value) return '';
  try{
    const u=new URL(value);
    return (u.protocol==='http:'||u.protocol==='https:') ? value : '';
  }catch(e){return '';}
}

function parseToolResults(json){
  try{
    const rows=JSON.parse(json||'[]');
    return Array.isArray(rows)?rows:[];
  }catch(e){return [];}
}

function parseToolUsage(r){
  if(!r||!r.usageJson) return null;
  try{
    const u=JSON.parse(r.usageJson);
    return (u&&typeof u==='object')?u:null;
  }catch(e){return null;}
}

function toolUsageSummary(r){
  const u=parseToolUsage(r);
  if(!u) return null;
  const stages=[u.decision,u.summary,u.final].filter(Boolean);
  if(!stages.length) return null;
  const prompt=stages.reduce((n,x)=>n+(x.promptTokens||0),0);
  const completion=stages.reduce((n,x)=>n+(x.completionTokens||0),0);
  const latency=stages.reduce((n,x)=>n+(x.latencyMs||0),0)+(r.searchLatencyMs||0);
  return {prompt, completion, latency};
}

function toolUsageRow(label, stage, missingNote){
  if(!stage){
    return `<tr><td>${esc(label)}</td><td colspan="5" class="hint">${esc(missingNote||'未执行')}</td></tr>`;
  }
  return `<tr><td>${esc(label)}</td><td>${esc(stage.model||'—')}</td>
    <td>${fmtNum(stage.promptTokens)}</td>
    <td>${fmtNum(stage.cacheHitTokens)} / ${fmtNum(stage.cacheMissTokens)}</td>
    <td>${fmtNum(stage.completionTokens)}</td>
    <td>${fmtNum(stage.latencyMs)} ms</td></tr>`;
}

function renderToolUsage(u){
  const stages=[u.decision,u.summary,u.final].filter(Boolean);
  const prompt=stages.reduce((n,x)=>n+(x.promptTokens||0),0);
  const completion=stages.reduce((n,x)=>n+(x.completionTokens||0),0);
  let html=`<h3 style="font-size:13px;color:var(--accent);margin:16px 0 6px">Token 消耗</h3>
    <table><thead><tr><th>阶段</th><th>模型</th><th>prompt</th><th>缓存命中 / 未命中</th><th>输出</th><th>耗时</th></tr></thead><tbody>
    ${toolUsageRow('主模型·工具判定',u.decision,'未执行')}
    ${toolUsageRow('总结子对话',u.summary,'未执行（搜索失败/无结果或旧记录）')}
    ${toolUsageRow('主对话·最终回复',u.final,'未执行')}
    </tbody></table>
    <div class="hint">合计：prompt ${fmtNum(prompt)} token，输出 ${fmtNum(completion)} token；注入主对话的【联网搜索】块估算 ≈ ${fmtNum(u.injectedTokens)} token；搜索 ${fmtNum(u.searchCount)} 条，摘要上限 ${fmtNum(u.summaryMaxChars)} 字${u.summaryModel?`；总结模型 ${esc(u.summaryModel)}`:''}。</div>`;
  return html;
}

function renderToolDetail(r){
  const st=TOOL_STATUS_TEXT[r.status]||[r.status||'未知状态',''];
  const u=parseToolUsage(r);
  const isNew=!!(r.summaryPrompt||r.summaryText||r.injectedBlock||r.usageJson);
  const footer=`<div style="margin-top:14px"><button class="primary" onclick="openSessionFromTool('${esc(r.sessionId)}')">打开所在会话</button></div>`;
  let html=`<div class="meta">
    <span><b>时间</b> ${fmtUnix(r.createdAt)}</span>
    <span><b>聊天</b> ${esc(r.chatName||short(r.chatId))}</span>
    <span><b>会话</b> <code>${esc(r.sessionId)}</code> · #${esc(r.seq)}</span>
    <span><b>本轮搜索</b> 第 ${fmtNum(r.attempt||1)} 次</span>
    <span><b>状态</b> <span class="tag ${st[1]}">${esc(st[0])}</span></span>
  </div>`;
  if(r.errorCode||r.errorMessage){
    html += `<div class="hint" style="color:var(--err)">${esc(r.errorCode||'')}${r.errorCode&&r.errorMessage?'：':''}${esc(r.errorMessage||'')}</div>`;
  }

  if(r.status==='not_called'){
    html += `<div class="hint">模型本轮没有调用联网搜索；回答由模型自身知识和当时上下文生成。</div>`;
    if(u) html += renderToolUsage(u);
    return html+footer;
  }

  if(r.status==='invalid'){
    html += `<div class="hint" style="color:var(--err)">模型输出了不合法的工具调用格式；本轮没有执行搜索，也没有把这段内容发给 QQ。</div>`;
    if(r.command) html += `<div class="conv"><div class="conv-head"><span class="role assistant">assistant</span><span>工具格式错误原文</span></div><div class="conv-body">${esc(r.command)}</div></div>`;
    return html+footer;
  }

  if(r.status==='limit_exceeded'){
    html += `<div class="hint" style="color:var(--err)">${esc(r.errorMessage||'已达到联网搜索次数上限')}；这次没有调用 Search API，本轮回复被丢弃。</div>`;
    if(r.command) html += `<div class="conv"><div class="conv-head"><span class="role assistant">assistant</span><span>模型工具指令（未执行）</span></div><div class="conv-body"><code>${esc(r.command)}</code></div></div>`;
    if(u) html += renderToolUsage(u);
    return html+footer;
  }

  html += `<div class="conv"><div class="conv-head"><span class="role assistant">assistant</span><span>工具指令（不发给 QQ）</span></div><div class="conv-body"><code>${esc(r.command||'—')}</code></div></div>`;
  html += `<div class="meta">
    <span><b>查询词</b> ${esc(r.query||'—')}</span>
    <span><b>结果</b> ${fmtNum(r.resultCount)} 条</span>
    ${r.searchLatencyMs!=null?`<span><b>Search API 耗时</b> ${fmtNum(r.searchLatencyMs)} ms</span>`:''}
  </div>`;

  if(u) html += renderToolUsage(u);
  else html += `<div class="hint">旧格式记录：没有分阶段 Token 统计和总结子对话。</div>`;

  const results=parseToolResults(r.resultsJson);
  if(results.length){
    html += `<h3 style="font-size:13px;color:var(--accent);margin:16px 0 6px">Search API 返回的原始结果</h3><ol style="margin:6px 0 0;padding-left:22px">`;
    results.forEach(x=>{
      const link=safeHttpUrl(x.url);
      const title=esc(x.title||'（无标题）');
      const titleHtml=link?`<a href="${esc(link)}" target="_blank" rel="noopener noreferrer">${title}</a>`:title;
      const meta=[x.siteName, x.publishedAt].filter(Boolean).map(esc).join(' · ');
      html += `<li style="margin-bottom:8px">${titleHtml}${meta?`<div class="hint" style="margin:0">${meta}</div>`:''}${x.snippet?`<div>${esc(x.snippet)}</div>`:''}${link?`<div class="hint" style="margin:0;word-break:break-all">${esc(link)}</div>`:''}</li>`;
    });
    html += '</ol>';
  } else {
    html += '<div class="hint">没有可展示的搜索结果。</div>';
  }

  if(isNew){
    html += `<h3 style="font-size:13px;color:var(--accent);margin:16px 0 6px">总结子对话（独立调用，不带主对话人设/历史/工具节）</h3>`;
    if(r.summaryPrompt){
      html += `<div class="conv"><div class="conv-head"><span class="role system">system</span><span>总结提示词</span></div><div class="conv-body">${esc(r.summaryPrompt)}</div></div>`;
    }
    if(r.resultBlock){
      html += `<details class="conv" open><summary class="conv-head"><span class="role user">user</span><span>查询词 + 搜索结果 + 字数要求</span></summary><div class="conv-body">${esc(r.resultBlock)}</div></details>`;
    }
    if(r.summaryText){
      html += `<div class="conv"><div class="conv-head"><span class="role assistant">assistant</span><span>摘要输出</span></div><div class="conv-body">${esc(r.summaryText)}</div></div>`;
    } else if(r.summaryPrompt){
      html += `<div class="hint">总结子对话没有产出有效摘要${r.errorCode?'（'+esc(r.errorCode)+'）':''}。</div>`;
    } else {
      html += `<div class="hint">搜索${r.status==='failed'?'失败':'没有结果'}，没有执行总结子对话。</div>`;
    }
    if(r.injectedBlock){
      html += `<div class="conv"><div class="conv-head"><span class="role user">user</span><span>实际加入主对话动态尾部的【联网搜索】块</span></div><div class="conv-body">${esc(r.injectedBlock)}</div></div>`;
    }
  } else {
    html += `<div class="hint">这是旧版流程记录：当时把原始搜索结果直接回传给了主对话，没有独立总结子对话。</div>`;
    if(r.resultBlock){
      html += `<details class="conv"><summary class="conv-head"><span class="role user">user</span><span>旧流程回填给主对话的搜索结果</span></summary><div class="conv-body">${esc(r.resultBlock)}</div></details>`;
    }
  }

  if(r.finalReply){
    html += `<div class="conv"><div class="conv-head"><span class="role assistant">assistant</span><span>最终回复</span></div><div class="conv-body">${esc(r.finalReply)}</div></div>`;
  } else if(u&&u.final==null){
    html += `<div class="hint">这次搜索后模型继续发起了下一次搜索，最终回复见后续搜索记录。</div>`;
  } else {
    html += `<div class="hint">本轮没有留下最终回复。</div>`;
  }
  return html+footer;
}

function openToolDetail(id){
  const r=toolRowCache.get(Number(id));
  if(!r){toast('找不到这条联网搜索记录');return;}
  document.getElementById('toolModalTitle').textContent='联网搜索详情'+(r.query?' · '+r.query:'');
  document.getElementById('toolModalBody').innerHTML=renderToolDetail(r);
  document.getElementById('toolModal').classList.add('open');
}

function closeToolDetail(){
  const modal=document.getElementById('toolModal');
  if(modal) modal.classList.remove('open');
}

function openSessionFromTool(sessionId){
  closeToolDetail();
  openSession(sessionId);
}

function renderRecentToolCalls(rows){
  return `<table><thead><tr><th>时间</th><th>聊天</th><th>查询词</th><th>结果</th><th>Token（入/出）</th><th>耗时</th><th>状态</th><th></th></tr></thead><tbody>`+
    rows.map(r=>{
      const st=TOOL_STATUS_TEXT[r.status]||[r.status||'未知状态',''];
      const u=toolUsageSummary(r);
      return `<tr class="clickable" onclick="openToolDetail(${r.id})">
        <td>${fmtUnix(r.createdAt)}</td>
        <td>${esc(r.chatName||short(r.chatId))}</td>
        <td>${r.attempt>1?'第'+r.attempt+'次 · ':''}${esc(r.query||'—')}</td>
        <td>${fmtNum(r.resultCount)}</td>
        <td>${u?`入 ${fmtNum(u.prompt)} / 出 ${fmtNum(u.completion)}`:'—'}</td>
        <td>${u?fmtNum(u.latency)+' ms':'—'}</td>
        <td><span class="tag ${st[1]}">${esc(st[0])}</span></td>
        <td><button class="ghost" style="padding:2px 8px">查看</button></td>
      </tr>`;
    }).join('')+'</tbody></table>';
}

function renderToolCallsPager(){
  const host=document.getElementById('toolCallsPager');
  if(!host) return;
  const st=toolHistory;
  if(!st.total){host.innerHTML='';return;}
  const pages=Math.max(1,Math.ceil(st.total/st.size));
  const nums=[];
  const add=p=>{if(p>=1&&p<=pages&&!nums.includes(p))nums.push(p);};
  add(1);
  for(let p=Math.max(2,st.page-2);p<=Math.min(pages-1,st.page+2);p++)add(p);
  add(pages);
  nums.sort((a,b)=>a-b);
  let html=`<div class="pager">
    <span>共 ${st.total} 条</span>
    <span>每页 ${st.size} 条</span>
    <span class="grow"></span>
    <button ${st.page<=1?'disabled':''} onclick="gotoToolHistoryPage(${st.page-1})">‹ 上一页</button>`;
  let previous=0;
  nums.forEach(p=>{
    if(previous && p-previous>1) html+='<span>…</span>';
    html+=`<button class="${p===st.page?'current':''}" onclick="gotoToolHistoryPage(${p})">${p}</button>`;
    previous=p;
  });
  html+=`<button ${st.page>=pages?'disabled':''} onclick="gotoToolHistoryPage(${st.page+1})">下一页 ›</button></div>`;
  host.innerHTML=html;
}

function gotoToolHistoryPage(page){
  const pages=Math.max(1,Math.ceil(toolHistory.total/toolHistory.size));
  toolHistory.page=Math.min(Math.max(1,page),pages);
  loadRecentToolCalls();
}

async function loadRecentToolCalls(){
  const box=document.getElementById('recentToolCalls');
  const meta=document.getElementById('toolCallsMeta');
  if(!box) return;
  const st=toolHistory;
  try{
    const r=await api(`/api/tool-calls?page=${st.page}&pageSize=${st.size}`)||{};
    st.total=Number(r.total)||0;
    st.page=Number(r.page)||1;
    const rows=Array.isArray(r.items)?r.items:[];
    rows.forEach(row=>toolRowCache.set(row.id,row));
    const pages=Math.max(1,Math.ceil(st.total/st.size));
    if(meta) meta.textContent=st.total?`共 ${st.total} 条 · 第 ${st.page}/${pages} 页（从新到旧）`:'还没有联网搜索记录';
    box.innerHTML=rows.length
      ? renderRecentToolCalls(rows)
      : '<div class="hint">还没有联网搜索记录。模型调用联网搜索后，这里会显示查询词、结果条数、Token 消耗和耗时。</div>';
    renderToolCallsPager();
  }catch(e){
    st.total=0;
    if(meta) meta.textContent='读取失败';
    box.innerHTML='<div class="hint" style="color:var(--err)">读取联网搜索记录失败：'+esc(e.message)+'</div>';
    renderToolCallsPager();
  }
}

async function clearToolHistory(){
  if(!confirm('确定清除全部联网搜索历史吗？\n清除后最近搜索列表和会话详情里的搜索记录不再显示。\n#统计 的历史搜索用量和每会话搜索次数上限不受影响。')) return;
  try{
    const r=await api('/api/tool-calls/clear',{method:'POST'})||{};
    toolHistory.page=1;
    toast(`已清除 ${fmtNum(r.removed??0)} 条搜索历史`);
    await loadRecentToolCalls();
  }catch(e){
    toast('清除失败：'+e.message);
  }
}

// 总结不是对话的一部分，但用户排查"它到底记住了什么"时最想看它：
// 模型收到的请求、返回的总结原文、以及最后真正写进记忆库的行，都摊开在这里。
function renderSessionSummary(s){
  const status = s.errorCode
    ? `<span class="tag err">${esc(s.errorCode)}</span>`
    : (s.parseOk
        ? (s.isNone ? '<span class="tag ok">无新增记忆（NONE）</span>' : '<span class="tag ok">已解析</span>')
        : '<span class="tag warn">格式未通过解析</span>');

  let html = `<h3 class="preview-title" style="margin-top:20px">总结（会话结束时发给模型的请求与返回）</h3>
    <div class="meta">
      <span><b>状态</b> ${status}</span>
      <span><b>模型</b> ${esc(s.model)}</span>
      <span><b>请求时间</b> ${fmtUnix(s.createdAt)}</span>
      <span><b>格式重试</b> ${s.attempts||0} 次</span>
      <span><b>入库</b> 成功 ${s.applied||0} · 跳过 ${s.skipped||0}</span>
      ${s.batchId?`<span><b>批次</b> <code>${esc(s.batchId)}</code></span>`:''}
    </div>`;

  html += `<div class="conv">
    <div class="conv-head">
      <span class="role assistant">assistant</span>
      <span class="tag">总结原文</span>
      <span style="flex:1"></span>
      <span class="hint" style="margin:0">NEW_PERSON / UPDATE_PERSON / NEW_EVENT / NAME / PIN</span>
    </div>
    <div class="conv-body">${esc(s.reply || (s.errorCode ? '（请求失败，没有返回内容）' : '（这一轮没有返回内容）'))}</div>
  </div>`;

  if((s.appliedLines||[]).length){
    html += `<details class="conv" open>
      <summary class="conv-head"><span class="tag ok">写入的记忆</span><span>${s.appliedLines.length} 条</span></summary>
      <div class="conv-body">${s.appliedLines.map(x=>esc(x)).join('\n')}</div>
    </details>`;
  }

  if((s.warnings||[]).length){
    html += `<details class="conv">
      <summary class="conv-head"><span class="tag warn">告警 ${s.warnings.length} 条</span>
        <span class="hint" style="margin:0">被拒或被跳过的行都在这里</span></summary>
      <div class="conv-body">${s.warnings.map(x=>esc(x)).join('\n')}</div>
    </details>`;
  }

  if((s.messages||[]).length){
    html += `<details class="conv">
      <summary class="conv-head"><span class="tag">总结请求 messages</span>
        <span>${s.messages.length} 条（前缀 + 全部回合 + 总结指令）</span></summary>
      <div class="conv-body">`;
    s.messages.forEach((m,i)=>{
      html += `<div style="margin-bottom:12px">
        <span class="role ${esc(m.role)}">${esc(m.role)}</span>
        <span class="tag">#${i+1}</span>
        <span class="tag">≈${fmtNum(m.tokens)} token</span>
        <div style="margin-top:4px;white-space:pre-wrap">${esc(m.content)}</div>
      </div>`;
    });
    html += `</div></details>`;
  }

  return html;
}

document.addEventListener('keydown',e=>{if(e.key==='Escape')closeSession();});

async function simulate(){
  const input=document.getElementById('simInput');
  const text=input.value.trim(); if(!text) return;
  input.value='';
  const log=document.getElementById('chatlog');
  log.innerHTML+=`<div class="msg me"><span class="who">我</span>${esc(text)}</div>`;
  try{
    const r=await api('/api/simulate',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({content:text})});
    (r.replies||[]).forEach(x=>{
      if(x.kind==='sticker') log.innerHTML+=`<div class="msg"><span class="who">${esc(x.label)}</span><img class="sticker-msg" src="${esc(x.imageUrl)}" alt="表情包"></div>`;
      else log.innerHTML+=`<div class="msg"><span class="who">${esc(x.label)}</span>${esc(x.content)}</div>`;
    });
    if(!(r.replies||[]).length) log.innerHTML+=`<div class="msg"><span class="who">系统</span><span style="color:var(--dim)">未触发回复：${esc(r.reason||'')}</span></div>`;
    log.scrollTop=log.scrollHeight;
  }catch(e){log.innerHTML+=`<div class="msg"><span class="who">系统</span>${esc(e.message)}</div>`;}
  loadStatus();
}

document.getElementById('simInput').addEventListener('keydown',e=>{if(e.key==='Enter')simulate();});
// ---------------------------------------------------------------- 表情包
let stickerRows=[], editingStickerId=0, stickerDataUrl='';

const STICKER_RESULT={sent:'已发送',skipped_probability:'概率不过',skipped_active:'无 msg_id',failed:'失败'};
const STICKER_MODE={passive:'被动',active:'主动'};

async function loadStickerSettings(){
  try{
    const ps=await api('/api/params');
    const get=n=>{const p=(ps||[]).find(x=>x.name===n);return p?p.value:undefined;};
    document.getElementById('stickerEnabled').checked=!!get('sticker_enabled');
    document.getElementById('stickerProbability').value=get('sticker_probability')??0.3;
    document.getElementById('stickerMinWeight').value=get('sticker_min_weight')??2;
    document.getElementById('stickerCooldown').value=get('sticker_cooldown_sec')??45;
    document.getElementById('stickerActive').checked=!!get('sticker_active_when_no_msg');
  }catch(e){/* 读不到就保持原样 */}
}

async function saveStickerSettings(){
  const hint=document.getElementById('stickerSettingsHint');
  hint.textContent='保存中…';
  try{
    await api('/api/params',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({
      sticker_enabled:document.getElementById('stickerEnabled').checked,
      sticker_probability:Number(document.getElementById('stickerProbability').value),
      sticker_min_weight:Number(document.getElementById('stickerMinWeight').value),
      sticker_cooldown_sec:Number(document.getElementById('stickerCooldown').value),
      sticker_active_when_no_msg:document.getElementById('stickerActive').checked
    })});
    hint.textContent='已保存';
    toast('表情包设置已保存');
    await loadStatus();
  }catch(e){hint.textContent='保存失败：'+e.message;}
}

function showStickerPreview(url){
  const img=document.getElementById('stickerPreview');
  if(url){img.src=url;img.style.display='block';}
  else{img.removeAttribute('src');img.style.display='none';}
}

document.getElementById('stickerFile').addEventListener('change',e=>{
  const f=e.target.files[0];
  if(!f) return;
  if(f.size>4*1024*1024){toast('图片超过 4MB');e.target.value='';return;}
  const reader=new FileReader();
  reader.onload=()=>{stickerDataUrl=reader.result;showStickerPreview(stickerDataUrl);};
  reader.readAsDataURL(f);
});

async function loadStickers(){
  try{
    stickerRows=await api('/api/stickers')||[];
  }catch(e){toast('表情包读取失败：'+e.message);return;}
  const tb=document.getElementById('stickers'); tb.innerHTML='';
  stickerRows.forEach(s=>{
    tb.innerHTML+=`<tr>
      <td>${s.imageUrl?`<img class="sticker-thumb" src="${esc(s.imageUrl)}" alt="">`:'<span class="hint">无图</span>'}</td>
      <td><code>${esc(s.keywords)}</code></td>
      <td>${s.enabled?'<span class="tag ok">启用</span>':'<span class="tag">停用</span>'}</td>
      <td>${s.useCount||0} 次</td>
      <td>${fmtUnix(s.lastSentAt)}</td>
      <td class="sticker-actions">
        <button class="ghost" onclick="editSticker(${s.id})">编辑</button>
        <button class="ghost" onclick="toggleSticker(${s.id},${!s.enabled})">${s.enabled?'停用':'启用'}</button>
        <button class="ghost" style="color:var(--err)" onclick="deleteSticker(${s.id})">删除</button>
      </td></tr>`;
  });
  if(!stickerRows.length) tb.innerHTML='<tr><td colspan="6" style="color:var(--dim)">还没有表情包。上传一张，填几个关键词试试。</td></tr>';
}

function editSticker(id){
  const s=stickerRows.find(x=>x.id===id); if(!s) return;
  editingStickerId=id; stickerDataUrl='';
  document.getElementById('stickerKeywords').value=s.keywords||'';
  document.getElementById('stickerItemEnabled').checked=!!s.enabled;
  document.getElementById('stickerFile').value='';
  showStickerPreview(s.imageUrl);
  document.getElementById('stickerFormTitle').textContent='编辑表情包 #'+id;
  document.getElementById('stickerSaveBtn').textContent='保存修改';
  document.getElementById('stickerSaveHint').textContent=
    `这张图已使用 ${s.useCount||0} 次${s.lastSentAt?'，最近一次 '+fmtUnix(s.lastSentAt):''}`;
  document.getElementById('stickerKeywords').scrollIntoView({behavior:'smooth',block:'center'});
}

function resetStickerForm(){
  editingStickerId=0; stickerDataUrl='';
  document.getElementById('stickerKeywords').value='';
  document.getElementById('stickerItemEnabled').checked=true;
  document.getElementById('stickerFile').value='';
  showStickerPreview('');
  document.getElementById('stickerFormTitle').textContent='上传表情包';
  document.getElementById('stickerSaveBtn').textContent='上传并保存';
  document.getElementById('stickerSaveHint').textContent='';
}

async function saveSticker(){
  const hint=document.getElementById('stickerSaveHint');
  const keywords=document.getElementById('stickerKeywords').value.trim();
  if(!keywords){hint.textContent='至少填一个关键词';return;}
  if(!editingStickerId && !stickerDataUrl){hint.textContent='先选一张图片';return;}
  const fileInput=document.getElementById('stickerFile');
  hint.textContent='保存中…';
  try{
    await api('/api/stickers',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({
      id:editingStickerId,
      keywords,
      enabled:document.getElementById('stickerItemEnabled').checked,
      dataUrl:stickerDataUrl,
      fileName:(fileInput.files[0]||{}).name||''
    })});
    toast(editingStickerId?'表情包已更新':'表情包已添加');
    resetStickerForm();
    await loadStickers();
    await loadStatus();
  }catch(e){hint.textContent='保存失败：'+e.message;}
}

async function toggleSticker(id,enabled){
  try{
    await api('/api/stickers/'+id+'/enabled',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({enabled})});
    await loadStickers();
  }catch(e){toast('操作失败：'+e.message);}
}

async function deleteSticker(id){
  if(!confirm('删除这张表情包？图片文件也会一起删掉。')) return;
  try{
    await api('/api/stickers/'+id,{method:'DELETE'});
    toast('已删除');
    if(editingStickerId===id) resetStickerForm();
    await loadStickers();
    await loadStatus();
  }catch(e){toast('删除失败：'+e.message);}
}

async function testSticker(){
  const text=document.getElementById('stickerTestText').value;
  const box=document.getElementById('stickerTestResult');
  if(!text.trim()){box.innerHTML='<div class="hint">先输入一段文本</div>';return;}
  box.innerHTML='<div class="hint">计算中…</div>';
  try{
    const r=await api('/api/stickers/test',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({text})});
    let html=`<div class="hint" style="margin-bottom:8px">总开关 ${r.enabled?'开':'关'} · 全局概率 ${r.probability} · 全局最低权重 ${r.threshold} · ${r.bestId?`本次会选 #${r.bestId}（得分 ${r.bestScore}）`:'没有图片达到阈值'}</div>`;
    html+='<table><thead><tr><th>图片</th><th>关键词</th><th>得分 / 阈值</th><th>命中</th><th>过阈值</th></tr></thead><tbody>';
    (r.scores||[]).forEach(s=>{
      html+=`<tr><td><img class="sticker-thumb" src="${esc(s.imageUrl)}" alt=""></td>
        <td><code>${esc(s.keywords)}</code>${s.enabled?'':' <span class="tag">停用</span>'}</td>
        <td>${s.score} / ${s.threshold}</td>
        <td>${esc(s.hitText)||'—'}</td>
        <td>${s.meets?'<span class="tag ok">是</span>':'<span class="tag">否</span>'}</td></tr>`;
    });
    html+='</tbody></table>';
    box.innerHTML=html;
  }catch(e){box.innerHTML='<div class="hint" style="color:var(--err)">试算失败：'+esc(e.message)+'</div>';}
}

async function loadStickerLog(){
  try{
    const st=paged.sticker;
    const r=await api(`/api/stickers/log?page=${st.page}&pageSize=${st.size}`)||{};
    st.page=r.page||1; st.total=r.total||0;
    const tb=document.getElementById('stickerLog'); tb.innerHTML='';
    (r.items||[]).forEach(row=>{
      const tone=row.result==='sent'?'ok':row.result==='failed'?'err':'';
      tb.innerHTML+=`<tr><td>${fmtUnix(row.createdAt)}</td>
        <td><code style="font-size:11px">${esc(short(row.chatId))}</code></td>
        <td><code>${esc(row.keywords)}</code><div class="hint">#${row.stickerId}</div></td>
        <td>${row.score} / ${row.threshold}</td>
        <td>${row.probability} / ${row.roll}</td>
        <td>${esc(STICKER_MODE[row.mode]||row.mode)}</td>
        <td><span class="tag ${tone}">${esc(STICKER_RESULT[row.result]||row.result)}</span></td></tr>`;
    });
    if(!(r.items||[]).length) tb.innerHTML='<tr><td colspan="7" style="color:var(--dim)">还没有命中记录。回复里出现关键词后这里会有记录（被概率拦下的也会记）。</td></tr>';
    renderPager('sticker','stickerLogPager');
  }catch(e){/* 忽略 */}
}

// ---------------------------------------------------------------- 识图（DeepSeek 识图 + 缓存）
const VISION_RESULT={hit:'命中缓存',ok:'调用成功',failed:'失败',timeout:'超时',empty:'空结果',blocked:'屏蔽词',limit:'每日上限',unsupported:'不支持格式',shared:'共用调用'};
let visionTestDataUrl='';

function fmtBytes(n){
  n=Number(n)||0;
  if(n>=1024*1024) return (n/1024/1024).toFixed(2)+' MB';
  if(n>=1024) return (n/1024).toFixed(1)+' KB';
  return n+' B';
}

function renderVisionStatus(status,stats){
  status=status||{}; stats=stats||{};
  const mode=status.mode||'off';
  const dot=document.getElementById('visionDot');
  if(mode==='ds') dot.className='dot '+((status.ds&&status.ds.available)?'on':'warn');
  else if(mode==='ocr') dot.className='dot '+((status.ocr&&status.ocr.available)?'on':'warn');
  else dot.className='dot';
  document.getElementById('visionModeText').textContent =
    mode==='ds' ? '图片识别：DeepSeek 识图（ds）' : mode==='ocr' ? '图片识别：本地 OCR（ocr）' : '图片识别：关闭（off）';
  const tag=document.getElementById('visionEngineTag');
  if(mode==='ds'){
    const ok=status.ds&&status.ds.available;
    tag.textContent=ok?'已配置 API Key':'未配置 API Key';
    tag.className='tag '+(ok?'ok':'warn');
  } else if(mode==='ocr'){
    const ok=status.ocr&&status.ocr.available;
    tag.textContent=ok?'OCR 可用':'OCR 不可用';
    tag.className='tag '+(ok?'ok':'warn');
  } else {
    tag.textContent='未启用';
    tag.className='tag';
  }
  const ocr=status.ocr||{}, ds=status.ds||{};
  document.getElementById('visionEngineHint').textContent =
    `本地 OCR：${ocr.name||'—'} · ${ocr.status||'—'}${ocr.enabled?'（当前模式）':''} ｜ DeepSeek 识图：${ds.status||'—'}${ds.enabled?'（当前模式）':''} · 模型 ${ds.model||'—'}`;
  document.getElementById('visionSettingsHint').textContent =
    `每图注入 ≤ ${ds.maxChars??'—'} 字（缓存保留完整摘要） · detail=${ds.detail||'—'} · 缓存${status.cacheEnabled?'开启':'关闭'}：${status.cacheTtlDays>0?status.cacheTtlDays+' 天未用过期':'永不过期'} · 上限 ${status.cacheMaxEntries} 条 / ${status.cacheMaxMb} MB · 每日调用上限 ${status.dailyMaxCalls>0?status.dailyMaxCalls+' 次':'不限'}`;
  const items=[
    ['缓存条数',stats.entries??0],
    ['预览占用',fmtBytes(stats.imageBytes)],
    ['累计命中',stats.totalHits??0],
    ['今日实际调用',stats.callsToday??0],
    ['今日 token',stats.tokensToday??0],
    ['识图记录条数',stats.logRows??0],
  ];
  document.getElementById('visionStats').innerHTML=items.map(([k,v])=>`<div class="stat"><div class="k">${esc(k)}</div><div class="v">${esc(v)}</div></div>`).join('');
}

async function refreshVision(){
  await loadVisionParams();
  await loadVisionCache();
  await loadVisionLog();
}

function searchVision(){
  paged.visionCache.page=1;
  loadVisionCache();
}

async function loadVisionCache(){
  const st=paged.visionCache;
  const q=document.getElementById('visionQuery').value.trim();
  const pf=document.getElementById('visionProfileFilter').value;
  const sort=document.getElementById('visionSort').value;
  try{
    const r=await api(`/api/vision/cache?q=${encodeURIComponent(q)}&profile=${encodeURIComponent(pf)}&sort=${encodeURIComponent(sort)}&page=${st.page}&pageSize=${st.size}`);
    renderVisionStatus(r.status,r.stats);
    st.page=r.page||1; st.total=r.total||0;
    const sel=document.getElementById('visionProfileFilter');
    const current=sel.value;
    const profiles=((r.stats&&r.stats.profiles)||[]).map(p=>p.profile);
    sel.innerHTML='<option value="">全部档位</option>'+profiles.map(p=>`<option value="${esc(p)}">${esc(p)}</option>`).join('');
    if(profiles.includes(current)) sel.value=current;
    const tb=document.getElementById('visionCacheRows'); tb.innerHTML='';
    (r.items||[]).forEach(row=>{
      const dims=(row.width&&row.height)?`${row.width}×${row.height} · `:'';
      tb.innerHTML+=`<tr>
        <td><input type="checkbox" class="vision-pick" value="${esc(row.cacheKey)}"></td>
        <td>${row.hasImage?`<img class="sticker-thumb" src="${esc(row.imageUrl)}" alt="" onclick="openVisionDetail('${esc(row.cacheKey)}')" style="cursor:pointer">`:'<span class="hint">无图</span>'}</td>
        <td style="max-width:320px">${esc(row.summary)}${row.willTruncate?`<div class="hint" style="margin:0">注入时按 ${row.maxChars} 字截断（缓存完整）</div>`:''}</td>
        <td><code title="SHA-256">${esc((row.sha256||'').slice(0,12))}…</code><div class="hint" style="margin:0">${esc(dims)}${fmtBytes(row.byteSize)}</div></td>
        <td><code title="${esc(row.profile)}">${esc(row.detail)} · ${row.maxChars}字</code><div class="hint" style="margin:0">MD5 ${esc((row.md5||'').slice(0,8))}…</div></td>
        <td>${row.hitCount||0} 次</td>
        <td>${row.lastHitAt?fmtUnix(row.lastHitAt):'—'}<div class="hint" style="margin:0">建于 ${fmtUnix(row.createdAt)}</div></td>
        <td class="vision-actions">
          <button class="ghost" onclick="openVisionDetail('${esc(row.cacheKey)}')">查看</button>
          <button class="ghost" style="color:var(--err)" onclick="deleteVisionItem('${esc(row.cacheKey)}')">删除</button>
        </td></tr>`;
    });
    if(!(r.items||[]).length) tb.innerHTML='<tr><td colspan="8" style="color:var(--dim)">还没有缓存图片。切换到 DeepSeek 识图（ds）并识别过图片后，缓存会自动出现在这里。</td></tr>';
    document.getElementById('visionCacheMeta').textContent=`共 ${st.total} 条`;
    document.getElementById('visionSelectAll').checked=false;
    renderPager('visionCache','visionCachePager');
  }catch(e){
    toast('识图缓存读取失败：'+e.message);
  }
}

function toggleAllVision(){
  const on=document.getElementById('visionSelectAll').checked;
  document.querySelectorAll('.vision-pick').forEach(el=>el.checked=on);
}

async function deleteSelectedVision(){
  const keys=[...document.querySelectorAll('.vision-pick:checked')].map(el=>el.value);
  if(!keys.length){toast('先勾选要删除的缓存');return;}
  if(!confirm(`删除选中的 ${keys.length} 条缓存？对应的预览图片也会一起删掉。`)) return;
  try{
    const r=await api('/api/vision/cache/delete',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({keys})});
    toast(`已删除 ${r.removed??keys.length} 条`);
    await refreshVision();
  }catch(e){toast('删除失败：'+e.message);}
}

async function deleteVisionItem(key){
  if(!confirm('删除这条识图缓存？对应的预览图片也会一起删掉。')) return;
  try{
    await api('/api/vision/cache/'+encodeURIComponent(key),{method:'DELETE'});
    toast('已删除');
    await refreshVision();
  }catch(e){toast('删除失败：'+e.message);}
}

async function cleanupVisionCache(){
  try{
    const r=await api('/api/vision/cache/cleanup',{method:'POST'});
    toast(`已清理 ${r.removed??0} 条（过期/超限）`);
    const hint=document.getElementById('visionCleanupHint');
    if(hint) hint.textContent=r.removed>0?`刚清理 ${r.removed} 条，剩余 ${r.entries} 条`:'没有需要清理的条目';
    await refreshVision();
  }catch(e){toast('清理失败：'+e.message);}
}

async function clearVisionCache(){
  if(!confirm('清空全部识图缓存？所有缓存摘要和对应预览图片都会被删除，之后同一张图需要重新调用 DeepSeek 识图。')) return;
  try{
    const r=await api('/api/vision/cache/clear',{method:'POST'});
    toast(`已清空 ${r.removed??0} 条`);
    await refreshVision();
  }catch(e){toast('清空失败：'+e.message);}
}

async function openVisionDetail(key){
  try{
    const row=await api('/api/vision/cache/'+encodeURIComponent(key));
    const body=document.getElementById('visionModalBody');
    const dims=(row.width&&row.height)?`${row.width}×${row.height}`:'—';
    body.innerHTML=`
      ${row.hasImage?`<img class="vision-detail-img" src="${esc(row.imageUrl)}" alt="缓存图片">`:'<div class="hint">这张缓存没有保存预览图片（保存图片开关关闭或文件已被清理）。</div>'}
      <label>完整摘要（缓存保存，${row.charCount} 字）${row.willTruncate?` <span class="tag warn">注入对话时按 ${row.maxChars} 字截断（不带截断标记）</span>`:''}</label>
      <div class="vision-summary-box">${esc(row.summary)}</div>
      <div class="vision-meta">
        <div><b>SHA-256：</b><code>${esc(row.sha256)}</code></div>
        <div><b>MD5：</b><code>${esc(row.md5)}</code></div>
        <div><b>缓存键：</b><code>${esc(row.cacheKey)}</code></div>
        <div><b>格式 / 尺寸 / 大小：</b>${esc(row.contentType||'—')} · ${esc(dims)} · ${fmtBytes(row.byteSize)}</div>
        <div><b>参数档位：</b><code>${esc(row.profile)}</code>（模型 ${esc(row.model)} · detail ${esc(row.detail)} · ≤${row.maxChars} 字）</div>
        <div><b>生成时 token / 耗时：</b>${row.lastPromptTokens!=null?`${row.lastPromptTokens} + ${row.lastCompletionTokens} token`:'—'} · ${row.lastLatencyMs!=null?row.lastLatencyMs+' ms':'—'}</div>
        <div><b>命中次数：</b>${row.hitCount||0} 次 · 最近命中：${row.lastHitAt?fmtUnix(row.lastHitAt):'—'} · 创建：${fmtUnix(row.createdAt)}</div>
      </div>
      <div style="display:flex;gap:8px;margin-top:12px;flex-wrap:wrap">
        <button class="ghost" onclick="copyVisionSummary()">复制摘要</button>
        <button class="ghost" style="color:var(--err)" onclick="deleteVisionItem('${esc(row.cacheKey)}').then(closeVisionDetail)">删除此条</button>
      </div>`;
    body.dataset.summary=row.summary||'';
    document.getElementById('visionModal').classList.add('open');
  }catch(e){toast('读取详情失败：'+e.message);}
}

function closeVisionDetail(){document.getElementById('visionModal').classList.remove('open');}

async function copyVisionSummary(){
  const text=document.getElementById('visionModalBody').dataset.summary||'';
  try{
    await navigator.clipboard.writeText(text);
    toast('摘要已复制');
  }catch(e){
    toast('复制失败，请手动选中复制');
  }
}

async function loadVisionLog(){
  try{
    const st=paged.visionLog;
    const r=await api(`/api/vision/log?page=${st.page}&pageSize=${st.size}`)||{};
    st.page=r.page||1; st.total=r.total||0;
    const tb=document.getElementById('visionLog'); tb.innerHTML='';
    (r.items||[]).forEach(row=>{
      const tone=(row.result==='hit'||row.result==='ok')?'ok':(row.result==='failed'||row.result==='unsupported')?'err':'warn';
      const tokens=row.called?`${row.promptTokens}/${row.completionTokens}`:'—';
      const excerpt=row.summaryExcerpt||row.error||'—';
      tb.innerHTML+=`<tr>
        <td>${fmtUnix(row.createdAt)}</td>
        <td><code style="font-size:11px" title="${esc(row.chatId)}">${esc(short(row.chatId))}</code></td>
        <td><code title="SHA-256">${esc((row.sha256||'').slice(0,12))}…</code></td>
        <td><span class="tag ${tone}">${esc(VISION_RESULT[row.result]||row.result)}</span></td>
        <td>${row.latencyMs!=null?row.latencyMs+' ms':'—'}</td>
        <td>${tokens}</td>
        <td>${esc(excerpt)}</td></tr>`;
    });
    if(!(r.items||[]).length) tb.innerHTML='<tr><td colspan="7" style="color:var(--dim)">还没有识图记录。切换到 DeepSeek 识图（ds）后，收到图片或命中缓存都会记录在这里。</td></tr>';
    renderPager('visionLog','visionLogPager');
  }catch(e){/* 忽略 */}
}

document.getElementById('visionTestFile').addEventListener('change',e=>{
  const f=e.target.files[0];
  const img=document.getElementById('visionTestPreview');
  visionTestDataUrl='';
  if(!f){img.removeAttribute('src');img.style.display='none';return;}
  if(f.size>10*1024*1024){toast('图片超过 10MB');e.target.value='';img.removeAttribute('src');img.style.display='none';return;}
  const reader=new FileReader();
  reader.onload=()=>{visionTestDataUrl=reader.result;img.src=visionTestDataUrl;img.style.display='block';};
  reader.readAsDataURL(f);
});

async function testVision(){
  const hint=document.getElementById('visionTestHint');
  const box=document.getElementById('visionTestResult');
  if(!visionTestDataUrl){box.innerHTML='<div class="hint">先选一张图片</div>';return;}
  const btn=document.getElementById('visionTestBtn');
  btn.disabled=true; hint.textContent='识别中…'; box.innerHTML='<div class="hint">正在调用 DeepSeek 识图…</div>';
  try{
    const r=await api('/api/vision/test',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({dataUrl:visionTestDataUrl})});
    if(!r.ok){
      box.innerHTML=`<div class="hint" style="color:var(--err)">失败：${esc(r.error||'未知错误')}</div>`;
      hint.textContent='失败';
    } else {
      const fp=r.fingerprint||{};
      box.innerHTML=`<div class="vision-meta">
        <div><b>完整摘要（缓存保存）：</b>${esc(r.text)}（${r.charCount??0} 字）</div>
        <div><b>注入对话（最多 ${r.maxChars} 字）：</b>${esc(r.promptText||'—')}${r.truncated?' <span class="tag warn">已按上限截断，摘要正文不带截断标记</span>':''}</div>
        <div><b>SHA-256：</b><code>${esc(fp.sha256)}</code></div>
        <div><b>MD5：</b><code>${esc(fp.md5)}</code></div>
        <div><b>格式 / 尺寸 / 大小：</b>${esc(fp.format)} · ${fp.width&&fp.height?fp.width+'×'+fp.height:'—'} · ${fmtBytes(fp.byteSize)}</div>
        <div><b>模型 / detail：</b>${esc(r.model)} / ${esc(r.detail)} · <b>耗时：</b>${r.latencyMs} ms · <b>token：</b>${r.usage.prompt} + ${r.usage.completion}</div>
        <div><b>当前档位是否已有缓存：</b>${r.cached?'是（正式识别会直接命中）':'否（本次测试不写缓存）'}</div>
      </div>`;
      hint.textContent='识别完成';
    }
  }catch(e){
    box.innerHTML=`<div class="hint" style="color:var(--err)">测试失败：${esc(e.message)}</div>`;
    hint.textContent='失败';
  }finally{
    btn.disabled=false;
  }
}

function esc(s){return (s==null?'':String(s)).replace(/[&<>"]/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;'}[c]));}
function short(h){return h?h.slice(0,14)+'…':'—';}
initPaged();loadConfig();loadStatus();loadMergeState();setInterval(loadStatus,5000);
</script>
</body>
</html>
""";
}
