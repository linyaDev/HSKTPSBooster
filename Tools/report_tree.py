#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
report_tree.py — build one self-contained HTML page from an HSK TPS Booster profiler dump,
laid out like the in-game report viewer (Ctrl+F11, Source/HSKPerformance/Viewer/):

  * Моды         — cost per mod, stacked by category (mods.csv).
  * Методы       — Category -> Mod -> Method tree (methods.csv).
  * Вещи (дефы)  — Kind -> Mod -> Def tree (defs.csv).
  * Обзор        — headline tiles, frame budget, frame / TPS / load charts, start state
                   (summary.txt, timeline.csv, frames.csv; report.md for older dumps).

Same colours, columns, number formats and texts as the in-game window, so a dump sent as a file
reads the same as on the author's screen. Any missing CSV just leaves its tab empty.

No internet, no dependencies beyond the Python standard library.

Usage:
    python report_tree.py <report-folder-or-methods.csv> [output.html]
"""

import csv
import io
import json
import os
import re
import sys


def _num(r, key):
    try:
        return float(r.get(key) or 0)
    except (TypeError, ValueError):
        return 0.0


def _csv(path):
    if not os.path.isfile(path):
        return []
    with io.open(path, encoding="utf-8-sig", newline="") as f:
        return [{(k or "").strip(): (v or "").strip() for k, v in r.items()} for r in csv.DictReader(f)]


def read_methods(d):
    out = []
    for r in _csv(os.path.join(d, "methods.csv")):
        if r.get("category") == "Calibration":
            continue
        out.append([r.get("category", "?"), r.get("mod", "?"), r.get("method", "?"), r.get("family", ""), r.get("extra", ""),
                    r.get("type", ""), round(_num(r, "excl_ms_s"), 4), round(_num(r, "calls_s"), 1),
                    round(_num(r, "avg_excl_us_per_call"), 3), round(_num(r, "worst_excl_ms"), 3)])
    return out


def read_defs(d):
    return [[r.get("kind", "?"), r.get("from_mod", "?"), r.get("def_name", "?"), "", "", "",
             round(_num(r, "ms_s"), 4), round(_num(r, "calls_s"), 1), round(_num(r, "avg_us_per_call"), 3), round(_num(r, "worst_ms"), 3)]
            for r in _csv(os.path.join(d, "defs.csv"))]


def read_mods(d):
    return [[r.get("mod", "?"), r.get("biggest_hook", ""), round(_num(r, "total_ms_s"), 4), round(_num(r, "tick_ms_s"), 4),
             round(_num(r, "update_ms_s"), 4), round(_num(r, "gui_ms_s"), 4), round(_num(r, "harmony_ms_s"), 4),
             round(_num(r, "calls_s"), 1), round(_num(r, "worst_call_ms"), 3), round(_num(r, "content_ms_s"), 4)]
            for r in _csv(os.path.join(d, "mods.csv"))]


def read_timeline(d):
    return [[_num(r, "t_s"), int(_num(r, "ticks")), int(_num(r, "frames")), _num(r, "avg_frame_ms"), _num(r, "max_frame_ms"),
             _num(r, "tick_ms"), _num(r, "update_ms"), _num(r, "gui_ms"), int(_num(r, "gc0")), int(_num(r, "gc1")),
             int(_num(r, "gc2")), _num(r, "heap_mb"), r.get("speed", "")]
            for r in _csv(os.path.join(d, "timeline.csv"))]


def read_frames(d):
    rows = _csv(os.path.join(d, "frames.csv"))
    return [round(_num(r, "t_s"), 3) for r in rows], [round(_num(r, "frame_ms"), 2) for r in rows]


def read_summary(d):
    """summary.txt (key=value), or the headline numbers picked out of report.md for older dumps — as ReportData.ReadSummary."""
    s, ctx = {}, []
    p = os.path.join(d, "summary.txt")
    if os.path.isfile(p):
        for line in io.open(p, encoding="utf-8-sig"):
            line = line.rstrip("\r\n")
            k, eq, v = line.partition("=")
            if not eq or not k:
                continue
            if k == "context":
                ctx.append(v)
            else:
                s[k] = v
        return s, ctx
    p = os.path.join(d, "report.md")
    if not os.path.isfile(p):
        return s, ctx
    t = io.open(p, encoding="utf-8-sig").read()

    def grab(rx, *keys):
        m = re.search(rx, t)
        if m:
            for i, k in enumerate(keys):
                s[k] = m.group(i + 1).strip()
    grab(r"Recorded ([0-9: \-]+), stopped by: ([^\n]*?)\.\s*\n", "recorded", "stop_reason")
    grab(r"Capture: \*\*([0-9.]+) s\*\*.*?, ([0-9]+) frames, ([0-9]+) ticks", "capture_s", "frames", "ticks")
    grab(r"FPS avg ([0-9.]+)\*\*, \*\*TPS avg ([0-9.]+)", "fps", "tps")
    grab(r"probe overhead removed\*\*: \*\*([0-9.]+) ms/s", "measured_ms_s")
    grab(r"so \*\*([0-9.]+) ms/s\*\*", "overhead_ms_s")
    grab(r"Per tick: average \*\*([0-9.]+) ms\*\*, worst single tick ([0-9.]+) ms", "tick_avg_ms", "tick_worst_ms")
    grab(r"\| whole frame \(measured by Unity\) \| ([0-9.]+) \|", "frame_avg_ms")
    grab(r"\| Root_Play\.Update, everything in it \| ([0-9.]+) \|", "budget_update_ms")
    grab(r"of which ticks \(DoSingleTick\) \| ([0-9.]+) \|", "budget_tick_ms")
    grab(r"\| UIRoot_Play\.UIRootOnGUI, everything in it \| ([0-9.]+) \|", "budget_gui_ms")
    grab(r"\| rest: rendering[^|]*\| ([0-9.]+) \|", "budget_rest_ms")
    grab(r"\|---:\|---:\|---:\|---:\|---:\|---:\|---:\|---:\|---:\|\s*\n\| ([0-9.]+) \| ([0-9.]+) \| ([0-9.]+) \| ([0-9.]+) \| ([0-9.]+) \| ([0-9.]+) \| ([0-9]+) \| ([0-9]+) \| ([0-9]+) \|",
         "frame_avg_ms", "frame_p50_ms", "frame_p90_ms", "frame_p95_ms", "frame_p99_ms", "frame_max_ms", "frames_over_33", "frames_over_50", "frames_over_100")
    m = re.search(r"Start state:\s*\n((?:- [^\n]*\n)+)", t)
    if m:
        ctx = [line[2:] for line in m.group(1).split("\n") if line.startswith("- ")]
    return s, ctx


def label(d):
    """2026-10-21 15:09:35 from a report-20261021-150935 folder name."""
    n = os.path.basename(os.path.normpath(d))
    m = re.match(r"^report-(\d{4})(\d{2})(\d{2})-(\d{2})(\d{2})(\d{2})", n)
    return "%s-%s-%s %s:%s:%s" % m.groups() if m else n


def build(d):
    summary, context = read_summary(d)
    ft, fm = read_frames(d)
    data = {
        "label": label(d), "summary": summary, "context": context,
        "methods": read_methods(d), "defs": read_defs(d), "mods": read_mods(d),
        "timeline": read_timeline(d), "frameT": ft, "frameMs": fm,
    }
    payload = json.dumps(data, ensure_ascii=False, separators=(",", ":")).replace("</", "<\\/")
    return TEMPLATE.replace("__TITLE__", "HSK TPS Booster — отчёт " + data["label"]).replace("__PAYLOAD__", payload), data


# The page mirrors Dialog_ReportViewer: palette, tab order, columns and texts come from ReportViewer.cs and
# Languages/Russian/Keyed/HSKTPSBooster.xml. Change both together.
TEMPLATE = r"""<!doctype html><html lang="ru"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>__TITLE__</title>
<style>
  :root{
    --bg:#1d1f20;--ink:#d9d9d9;--soft:#adb3b8;--white:#fff;
    --panel:rgba(255,255,255,.05);--divider:rgba(255,255,255,.10);--outline:rgba(255,255,255,.15);
    --btn:rgba(0,0,0,.25);--sel:rgba(255,255,255,.16);--hover:rgba(255,255,255,.06);--grid:rgba(255,255,255,.07);
    --tick:#8cc773;--upd:#80a3d1;--gui:#a894cc;--har:#73b8b8;--rest:#6b7078;--def:#80a3d1;--frame:#80858c;
    --tickf:#658c56;--updf:#5d7593;--guif:#776b90;--restf:#505459;  /* large areas: the colour 35% toward the background */
    --warn:#e0bd6b;--bad:#e69466;--awful:#e6756b;
    --sans:system-ui,-apple-system,"Segoe UI",Roboto,Arial,sans-serif;
  }
  *{box-sizing:border-box}
  body{margin:0;background:#15181b;color:var(--ink);font:14px/1.4 var(--sans);-webkit-font-smoothing:antialiased}
  .win{max-width:1240px;margin:20px auto;padding:16px;background:var(--bg);border:1px solid #616c7a}
  .top{display:flex;gap:8px;align-items:center;flex-wrap:wrap}
  .btn{font:inherit;color:var(--ink);background:var(--btn);border:1px solid var(--outline);height:30px;padding:0 14px;cursor:pointer}
  .btn:hover{background:var(--hover)}
  .btn[aria-selected="true"]{background:var(--sel);color:var(--white)}
  .label{height:30px;display:flex;align-items:center;padding:0 14px;border:1px solid var(--outline);background:var(--btn);min-width:300px;justify-content:center}
  .tiny{font-size:12px;color:var(--soft)}
  .head{margin:8px 0 8px;font-size:14px;color:var(--ink)}
  .tabs{display:flex;gap:4px;flex-wrap:wrap}
  .tabs .btn{width:196px;height:30px}
  .body{border:1px solid var(--outline);margin-top:4px;padding:10px;min-height:600px}
  .legend{display:flex;gap:16px;flex-wrap:wrap;font-size:12px;color:var(--soft);margin-bottom:2px}
  .legend i{display:inline-block;width:10px;height:10px;margin-right:4px;vertical-align:-1px}
  .hint{font-size:12px;color:var(--soft);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;height:20px;line-height:20px;margin-bottom:4px}
  .scroll{overflow-x:auto}
  table.t{width:100%;border-collapse:separate;border-spacing:0;table-layout:fixed;min-width:820px}
  .t th{font-weight:400;color:var(--soft);text-align:right;padding:0 4px;height:22px;border-bottom:1px solid var(--divider);white-space:nowrap;user-select:none}
  .t th.l{text-align:left}
  .t th.sort{cursor:pointer} .t th.sort:hover{color:var(--ink)} .t th.on{color:var(--white)}
  .t td{padding:0 4px;text-align:right;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;font-variant-numeric:tabular-nums;color:var(--soft)}
  .t td.name{text-align:left;color:var(--ink)}
  .t td.ms{color:var(--white)}
  .t tr.r td{height:28px}
  .t.tree tr.r td{height:26px}
  .t tbody tr.r:hover td{background:var(--hover)}
  .t tbody tr.r{cursor:pointer}
  .t tr.cat td{border-top:1px solid var(--divider)}
  .t tbody tr.cat:first-child td{border-top:0}
  .t tr.r td.name{color:#ebebeb}
  .t tr.open td.name{font-weight:700}
  .t tr.cat td.name{position:relative}
  .t tr.cat td.name::before{content:"";position:absolute;left:0;top:4px;bottom:4px;width:3px;background:var(--c)}
  .tw{display:inline-block;width:16px;color:var(--soft);font-size:11px}
  .bar{height:12px;display:flex}
  .bar i{display:block;height:100%}
  .search{display:flex;gap:8px;align-items:center;margin-bottom:4px;flex-wrap:wrap}
  .search input{font:inherit;width:360px;max-width:100%;height:28px;padding:0 8px;color:var(--ink);background:rgba(0,0,0,.35);border:1px solid var(--outline);outline:none}
  .search input:focus{border-color:#8a8f94}
  .search .btn{height:28px;width:120px;padding:0}
  .empty{padding:20px 4px;color:var(--soft)}
  .tiles{display:grid;grid-template-columns:repeat(7,minmax(0,1fr));gap:8px}
  .tile{background:var(--panel);border:1px solid var(--outline);text-align:center;padding:6px 2px 6px}
  .tile b{display:block;font-size:22px;font-weight:400;line-height:30px}
  .tile span{font-size:12px;color:var(--soft)}
  h3{font-size:14px;font-weight:400;margin:16px 0 4px}
  .budget{display:flex;height:26px}
  .budget div{display:flex;align-items:center;justify-content:center;overflow:hidden;font-size:12px;color:#fff;white-space:nowrap}
  .chart{position:relative;margin-bottom:4px}
  .chart svg{display:block;width:100%}
  .tip{position:fixed;pointer-events:none;background:rgba(20,20,20,.92);border:1px solid var(--outline);padding:6px 8px;font-size:12px;white-space:pre-line;display:none;z-index:9;max-width:520px}
  .ctx{font-size:12px;color:var(--soft)}
  @media (max-width:900px){.tiles{grid-template-columns:repeat(3,minmax(0,1fr))}.tabs .btn{width:auto;flex:1}}
</style></head><body>
<div class="win">
  <div class="top">
    <div class="label" id="label"></div>
    <span class="tiny">Ctrl+F9 - новая запись, Ctrl+F11 - открыть/закрыть это окно в игре</span>
  </div>
  <div class="head" id="headline"></div>
  <div class="tabs" role="tablist">
    <button class="btn" role="tab" data-tab="mods">Моды</button>
    <button class="btn" role="tab" data-tab="methods">Методы</button>
    <button class="btn" role="tab" data-tab="defs">Вещи (дефы)</button>
    <button class="btn" role="tab" data-tab="overview">Обзор</button>
  </div>
  <div class="body" id="body"></div>
</div>
<div class="tip" id="tip"></div>
<script id="data" type="application/json">__PAYLOAD__</script>
<script>
const D = JSON.parse(document.getElementById("data").textContent);
const S = D.summary || {};
const C = {Tick:"var(--tick)",Update:"var(--upd)",GUI:"var(--gui)",Harmony:"var(--har)"};
const CATLABEL = {Tick:"Тик (симуляция)",Update:"Кадр (Update, рисование)",GUI:"Интерфейс (GUI)",Harmony:"Патчи Harmony"};
const css = n => getComputedStyle(document.documentElement).getPropertyValue(n).trim();
const num = k => { const v = parseFloat(S[k]); return isNaN(v) ? NaN : v; };
const F = (v,d) => (v==null||isNaN(v)) ? "—" : Number(v).toFixed(d);
function Count(v){ if(v==null||isNaN(v)) return "—"; const a=Math.abs(v);
  if(a>=1e6) return +(v/1e6).toFixed(2)+"M"; if(a>=1e5) return Math.round(v/1e3)+"K"; if(a>=1e4) return +(v/1e3).toFixed(1)+"K";
  return Math.round(v).toString().replace(/\B(?=(\d{3})+(?!\d))/g," "); }
const esc = s => String(s==null?"":s).replace(/[&<>"]/g,c=>({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;"}[c]));

// ---------- tooltip
const tip = document.getElementById("tip");
document.addEventListener("mousemove", e => {
  const el = e.target.closest("[data-tip]");
  if(!el){ tip.style.display="none"; return; }
  tip.textContent = el.getAttribute("data-tip"); tip.style.display="block";
  const x = Math.min(e.clientX+14, innerWidth-tip.offsetWidth-8), y = e.clientY+18+tip.offsetHeight>innerHeight ? e.clientY-tip.offsetHeight-10 : e.clientY+18;
  tip.style.left=x+"px"; tip.style.top=y+"px";
});
function showTip(text, e){ tip.textContent=text; tip.style.display="block";
  tip.style.left=Math.min(e.clientX+14, innerWidth-tip.offsetWidth-8)+"px"; tip.style.top=(e.clientY+18)+"px"; }

// ---------- header
document.getElementById("label").textContent = D.label;
(function(){ const p=[]; const cap=num("capture_s");
  if(!isNaN(cap)) p.push(`запись ${F(cap,1)} с, ${F(num("frames"),0)} кадров, ${F(num("ticks"),0)} тиков`);
  if(D.timeline.length){ const c={}; for(const s of D.timeline) c[s[12]]=(c[s[12]]||0)+1; p.push("скорость "+Object.keys(c).sort((a,b)=>c[b]-c[a])[0]); }
  if(S.stop_reason) p.push("остановлено: "+S.stop_reason);
  const t=p.join("   ·   "); document.getElementById("headline").textContent = t.charAt(0).toUpperCase()+t.slice(1); })();

// ---------- tabs
let tab = "mods";
const body = document.getElementById("body");
function setTab(t){ tab=t; document.querySelectorAll(".tabs .btn").forEach(b=>b.setAttribute("aria-selected", b.dataset.tab===t)); draw(); }
document.querySelectorAll(".tabs .btn").forEach(b=>b.addEventListener("click",()=>setTab(b.dataset.tab)));
function draw(){ if(tab==="mods") drawMods(); else if(tab==="overview") drawOverview(); else trees[tab].draw(); }
const legend = items => `<div class="legend">${items.map(([c,l])=>`<span><i style="background:${c}"></i>${esc(l)}</span>`).join("")}</div>`;
const hint = t => `<div class="hint" data-tip="${esc(t)}">${esc(t)}</div>`;

// ---------- mods
const modHeat = {};
for(const r of D.methods){ const h=r[6]>6?2:r[6]>3?1:0; if(h>(modHeat[r[1]]||0)) modHeat[r[1]]=h; }
function drawMods(){
  const rows = D.mods.filter(m=>m[2]>0.0005||m[9]>0.0005);
  let max = Math.max(1e-9, ...rows.map(m=>m[2]));
  let h = legend([[C.Tick,CATLABEL.Tick],[C.Update,CATLABEL.Update],[C.GUI,CATLABEL.GUI],[C.Harmony,CATLABEL.Harmony]]);
  h += hint('Собственное время кода каждого мода в мс за секунду реального времени (1000 = вся секунда). "Контент" - время, потраченное на вещи и болезни из этого мода (пересекается с остальным, не складывать). Клик по моду - его методы. Полоска жёлтая, если у мода есть метод дороже 3 мс/с, красная - дороже 6.');
  if(!rows.length){ body.innerHTML = h + `<div class="empty">В этом отчёте нет таких данных.</div>`; return; }
  h += `<div class="scroll"><table class="t"><thead><tr><th class="l" style="width:26%">&nbsp;</th><th style="width:44%">&nbsp;</th><th style="width:10%">мс/с</th><th style="width:10%">контент</th><th style="width:10%">худший, мс</th></tr></thead><tbody>`;
  for(const m of rows){
    const [mod,top,total,tk,up,gu,ha,cs,worst,content] = m;
    const heat = modHeat[mod]||0;   // a method over 3 / 6 ms/s: the whole bar in the warning colour
    const parts = heat ? `<i style="width:${total/max*100}%;background:${heat===2?"var(--awful)":"var(--warn)"}"></i>` : [[tk,C.Tick],[up,C.Update],[gu,C.GUI],[ha,C.Harmony]].filter(p=>p[0]>0).map(p=>`<i style="width:${p[0]/max*100}%;background:${p[1]}"></i>`).join("");
    const t = `${mod}\n\nВсего: ${F(total,2)} мс/с\nТик: ${F(tk,2)}, кадр: ${F(up,2)}, интерфейс: ${F(gu,2)}, Harmony: ${F(ha,2)}\nВызовов в секунду: ${F(cs,0)}\nХудший вызов: ${F(worst,2)} мс\nКонтент (вещи этого мода): ${F(content,2)} мс/с\nСамый дорогой метод: ${top}\n\nКлик - показать методы мода.`;
    h += `<tr class="r" data-mod="${esc(mod)}" data-tip="${esc(t)}"><td class="name">${esc(mod)}</td><td><div class="bar">${parts}</div></td><td class="ms">${F(total,2)}</td><td>${content>0?F(content,2):""}</td><td>${F(worst,2)}</td></tr>`;
  }
  body.innerHTML = h + `</tbody></table></div>`;
  body.querySelectorAll("tr[data-mod]").forEach(r=>r.addEventListener("click",()=>{ trees.methods.query=r.dataset.mod; trees.methods.closed.clear(); setTab("methods"); }));
}

// ---------- trees (Category -> Mod -> Method, Kind -> Mod -> Def)
class Tree{
  constructor(rows, methods){ this.rows=rows; this.methods=methods; this.open=new Set(); this.closed=new Set(); this.query=""; this.sort=0; }
  key(n){ return this.sort===1?n.cs : this.sort===2?(n.leaf?n.leaf[8]:(n.cs>0?n.ms*1000/n.cs:0)) : this.sort===3?n.w : n.ms; }
  isOpen(k){ return this.query.trim() ? !this.closed.has(k) : this.open.has(k); }
  build(){
    const q=this.query.trim().toLowerCase(), roots=[], byCat=new Map(), byMod=new Map();
    for(const r of this.rows){
      if(q && ![r[2],r[1],r[4],r[3],r[5]].some(s=>s&&s.toLowerCase().includes(q))) continue;
      let c=byCat.get(r[0]); if(!c){ c={key:r[0],label:this.methods?(CATLABEL[r[0]]||r[0]):r[0],cat:r[0],lv:0,kids:[],ms:0,cs:0,w:0,n:0}; byCat.set(r[0],c); roots.push(c); }
      const mk=r[0]+"\u0001"+r[1]; let m=byMod.get(mk); if(!m){ m={key:mk,label:r[1],cat:r[0],lv:1,kids:[],ms:0,cs:0,w:0,n:0}; byMod.set(mk,m); c.kids.push(m); }
      const heat=r[6]>6?2:r[6]>3?1:0;   // a group takes its hottest method's colour
      m.kids.push({label:r[2],cat:r[0],lv:2,leaf:r,ms:r[6],cs:r[7],w:r[9],heat});
      for(const n of [m,c]){ n.ms+=r[6]; n.cs+=r[7]; n.w=Math.max(n.w,r[9]); n.n++; n.heat=Math.max(n.heat||0,heat); }
    }
    const cmp=(a,b)=>this.key(b)-this.key(a);
    roots.sort(cmp); for(const c of roots){ c.kids.sort(cmp); for(const m of c.kids) m.kids.sort(cmp); }
    this.total=roots.reduce((s,n)=>s+n.ms,0); this.max=[1e-9,1e-9,1e-9]; this.vis=[];
    const walk=n=>{ this.vis.push(n); if(n.ms>this.max[n.lv]) this.max[n.lv]=n.ms; if(n.kids&&this.isOpen(n.key)) n.kids.forEach(walk); };
    roots.forEach(walk);
  }
  draw(){
    const focused = document.activeElement && document.activeElement.id==="q", pos = focused ? document.activeElement.selectionStart : 0;
    this.build();
    let h = `<div class="search"><input id="q" type="text" placeholder="Поиск: метод, мод, тип, деф..." value="${esc(this.query)}" autocomplete="off">
      <button class="btn" id="exp">Раскрыть всё</button><button class="btn" id="col">Свернуть всё</button>${this.query?`<button class="btn" id="clr" style="width:90px">Сбросить</button>`:""}</div>`;
    h += hint(this.methods
      ? `Категория → мод → метод. Время собственное (без вложенных замеренных методов), поэтому строки можно складывать; всего ${F(this.total,1)} мс/с. Клик по методу копирует его имя. Клик по заголовку столбца меняет сортировку. Полоски методов: жёлтые - больше 3 мс/с, красные - больше 6; категория и мод берут цвет самого дорогого метода внутри.`
      : `Тип → мод → деф: на какие вещи, болезни и работы ушло время тика и кадра (код всех модов вместе); всего ${F(this.total,1)} мс/с. Клик по дефу копирует его имя. Полоски дефов: жёлтые - больше 3 мс/с, красные - больше 6; тип и мод берут цвет самого дорогого дефа внутри.`);
    if(!this.vis.length){ body.innerHTML = h + `<div class="empty">${this.rows.length?"Ничего не найдено.":"В этом отчёте нет таких данных."}</div>`; this.wire(focused,pos); return; }
    const heads=[["мс/с",0],["доля",-1],["вызовов/с",1],["мкс/вызов",2],["худший, мс",3]];
    h += `<div class="scroll"><table class="t tree"><thead><tr><th class="l" style="width:40%">&nbsp;</th><th style="width:12%">&nbsp;</th>${heads.map(([t,s])=>`<th style="width:9.6%" class="${s>=0?"sort":""}${s===this.sort?" on":""}" data-sort="${s}">${t}${s===this.sort?" ▾":""}</th>`).join("")}</tr></thead><tbody>`;
    this.vis.forEach((n,i)=>{
      const color = this.methods ? (C[n.cat]||"var(--def)") : "var(--def)";
      const fill = Math.min(1, n.ms/this.max[n.lv])*100;
      const lab = n.label + (n.kids?`  (${n.n})`:"");
      const t = n.leaf ? this.leafTip(n.leaf) : `${n.label}\n\nмс/с: ${F(n.ms,3)}\nвызовов/с: ${F(n.cs,0)}\nхудший, мс: ${F(n.w,3)}`;
      h += `<tr class="r ${n.lv===0?"cat":"lv"+n.lv}${n.kids&&this.isOpen(n.key)?" open":""}" data-i="${i}" data-tip="${esc(t)}" style="--c:${color}">
        <td class="name" style="padding-left:${4+n.lv*18}px"><span class="tw">${n.kids?(this.isOpen(n.key)?"▼":"▶"):""}</span>${esc(lab)}</td>
        <td><div class="bar"><i style="width:${fill}%;background:${n.heat===2?"var(--awful)":n.heat===1?"var(--warn)":color}"></i></div></td>
        <td class="ms">${F(n.ms, n.ms>=10?1:2)}</td><td>${this.total>0?F(n.ms/this.total*100,1)+"%":""}</td>
        <td>${Count(n.cs)}</td><td>${n.leaf?F(n.leaf[8],2):""}</td><td>${F(n.w,2)}</td></tr>`;
    });
    body.innerHTML = h + `</tbody></table></div>`;
    this.wire(focused,pos);
  }
  leafTip(r){ let s=r[2]; if(r[5]) s+="\n"+r[5]; if(r[4]) s+="\n"+r[4];
    return s+`\n\nМод: ${r[1]}\nГруппа хуков: ${r[3]||"—"}\n${F(r[6],3)} мс/с, ${F(r[7],0)} вызовов/с, ${F(r[8],3)} мкс за вызов, худший вызов ${F(r[9],3)} мс\n\nКлик - скопировать имя.`; }
  wire(focused,pos){
    const q=document.getElementById("q");
    q.addEventListener("input",()=>{ this.query=q.value; this.closed.clear(); this.draw(); });
    if(focused){ q.focus(); q.setSelectionRange(pos,pos); }
    document.getElementById("exp").onclick=()=>{ for(const r of this.rows){ this.open.add(r[0]); this.open.add(r[0]+"\u0001"+r[1]); } this.closed.clear(); this.draw(); };
    document.getElementById("col").onclick=()=>{ this.open.clear(); for(const r of this.rows){ this.closed.add(r[0]); this.closed.add(r[0]+"\u0001"+r[1]); } this.draw(); };
    const clr=document.getElementById("clr"); if(clr) clr.onclick=()=>{ this.query=""; this.closed.clear(); this.draw(); };
    body.querySelectorAll("th.sort").forEach(th=>th.onclick=()=>{ this.sort=+th.dataset.sort; this.draw(); });
    body.querySelectorAll("tr[data-i]").forEach(tr=>tr.onclick=()=>{
      const n=this.vis[+tr.dataset.i];
      if(n.kids){ const set=this.query.trim()?this.closed:this.open; if(set.has(n.key)) set.delete(n.key); else set.add(n.key); this.draw(); }
      else if(navigator.clipboard) navigator.clipboard.writeText(n.leaf[2]);
    });
  }
}
const trees = {methods:new Tree(D.methods,true), defs:new Tree(D.defs,false)};

// ---------- overview
function nice(x){ const p=Math.pow(10,Math.floor(Math.log10(x))), m=x/p; return (m<=1?1:m<=2?2:m<=5?5:10)*p; }
/** Chart in the in-game style: y grid with labels, reference lines, x axis in seconds; columns(plot) draws the bars. */
function chart(title, maxY, seconds, n, drawCol, refs, hover, legendItems){
  const W=1180, H=170, L=44, T=4, PW=W-L-4, PH=H-T-18;
  const step=nice(Math.max(1e-6,maxY)/4), top=Math.max(step, Math.ceil(maxY/step)*step);
  const Y=v=>T+PH-Math.min(v,top)/top*PH;
  let g=`<rect x="${L}" y="${T}" width="${PW}" height="${PH}" fill="rgba(255,255,255,.03)" stroke="var(--outline)"/>`;
  for(let v=0; v<=top+step*0.01; v+=step) g+=`<line x1="${L}" x2="${L+PW}" y1="${Y(v)}" y2="${Y(v)}" stroke="var(--grid)"/><text x="${L-4}" y="${Y(v)+4}" text-anchor="end">${v>=100||step>=1?v.toFixed(0):+v.toFixed(2)}</text>`;
  const cols=Math.min(n, PW), cw=PW/cols, gap=cw>=5?1:0, idx=[];
  for(let c=0;c<cols;c++){ const a=Math.floor(c*n/cols), b=Math.max(a+1,Math.floor((c+1)*n/cols)); let best=a;
    for(let i=a+1;i<b&&i<n;i++) if(drawCol.key(i)>drawCol.key(best)) best=i;
    idx.push(best); g+=drawCol.draw(best, L+c*cw, Math.max(1,cw-gap), Y, top); }
  for(const [v,color,lab,left] of refs) if(v<=top){ const y=Y(v), ly=y-18<T?y+2:y-18, lw=lab.length*6.2+8, lx=left?L+4:L+PW-lw-4;
    g+=`<line x1="${L}" x2="${L+PW}" y1="${y}" y2="${y}" stroke="${color}" stroke-opacity=".8" stroke-dasharray="5 4"/><rect x="${lx}" y="${ly}" width="${lw}" height="16" fill="rgba(20,20,23,.85)"/><text x="${lx+lw/2}" y="${ly+12}" text-anchor="middle" fill="${color}">${lab}</text>`; }
  if(seconds>0){ const s=nice(seconds/8); for(let t=0;t<=seconds+1e-6;t+=s) g+=`<text x="${L+t/seconds*PW}" y="${H-3}" text-anchor="middle">${+t.toFixed(1)} s</text>`; }
  g+=`<rect class="hov" x="0" y="${T}" width="0" height="${PH}" fill="rgba(255,255,255,.10)"/>`;
  const id="c"+Math.random().toString(36).slice(2);
  setTimeout(()=>{ const svg=document.getElementById(id); if(!svg) return; const hr=svg.querySelector(".hov");
    svg.addEventListener("mousemove",e=>{ const b=svg.getBoundingClientRect(), x=(e.clientX-b.left)/b.width*W; const c=Math.floor((x-L)/cw);
      if(c<0||c>=cols){ hr.setAttribute("width",0); tip.style.display="none"; return; }
      hr.setAttribute("x",L+c*cw); hr.setAttribute("width",Math.max(1,cw)); showTip(hover(idx[c]),e); });
    svg.addEventListener("mouseleave",()=>{ hr.setAttribute("width",0); tip.style.display="none"; }); });
  return `<h3>${esc(title)}</h3><div class="chart"><svg id="${id}" viewBox="0 0 ${W} ${H}" font-size="11" fill="var(--soft)" font-family="inherit">${g}</svg></div>${legendItems?`<div style="padding-left:44px">${legend(legendItems)}</div>`:""}`;
}
const rect=(x,w,y0,y1,c)=>`<rect x="${x}" y="${Math.min(y0,y1)}" width="${w}" height="${Math.max(0,Math.abs(y0-y1))}" fill="${c}"/>`;
function secondText(s){ return `Секунда ${F(s[0],0)}: ${s[1]} тиков, ${s[2]} кадров, кадр в среднем ${F(s[3],1)} мс, худший ${F(s[4],1)} мс\nТики ${F(s[5],0)} мс, логика кадра ${F(Math.max(0,s[6]-s[5]),0)} мс, интерфейс ${F(s[7],0)} мс\nСборки мусора GC0/1/2: ${s[8]}/${s[9]}/${s[10]}, память ${F(s[11],0)} МБ, скорость ${s[12]}`; }

function drawOverview(){
  let h="";
  const p99=num("frame_p99_ms");
  const tiles=[[F(num("tps"),0),"TPS (тиков в секунду)","","Сколько тиков симуляции игра успевала в секунду. На скорости x1 цель - 60, на максимальной - сколько вытянет процессор."],
    [F(num("fps"),1),"FPS","","Кадров в секунду за время записи."],
    [F(num("frame_avg_ms"),1),"кадр в среднем, мс","","Среднее время кадра. 16.7 мс = 60 FPS, 33.3 мс = 30 FPS."],
    [F(p99,1),"1% худших кадров, мс", isNaN(p99)?"":p99>100?"var(--awful)":p99>50?"var(--bad)":p99>33.4?"var(--warn)":"","99-й перцентиль: 1% кадров были дольше этого. Это и есть ощущаемые подлагивания. Жёлтый - больше 33 мс, оранжевый - больше 50, красный - больше 100."],
    [F(num("tick_avg_ms"),2),"тик в среднем, мс","","Среднее время одного тика со всем, что в нём выполняется (вместе с накладными расходами замера)."],
    [F(num("tick_worst_ms"),1),"худший тик, мс","","Самый долгий одиночный тик за запись."],
    [F(num("overhead_ms_s"),0),"замер съел, мс/с","var(--soft)","Сколько миллисекунд в секунду стоил сам замер. Это уже вычтено из таблиц методов и модов, но игра во время записи шла медленнее обычного."]];
  h+=`<div class="tiles">${tiles.map(([v,c,col,t])=>`<div class="tile" data-tip="${esc(t)}"><b style="${col?"color:"+col:""}">${v}</b><span>${c}</span></div>`).join("")}</div>`;

  const upd=num("budget_update_ms"), gui=num("budget_gui_ms"), rest=num("budget_rest_ms"); let tick=num("budget_tick_ms"); if(isNaN(tick)) tick=0;
  if(!isNaN(upd)&&!isNaN(gui)&&!isNaN(rest)){
    const updOnly=Math.max(0,upd-tick), total=tick+updOnly+gui+rest;
    if(total>0){
      const seg=[[tick,"var(--tickf)","тики"],[updOnly,"var(--updf)","логика кадра"],[gui,"var(--guif)","интерфейс"],[rest,"var(--restf)","отрисовка, видеокарта, движок"]];
      h+=`<h3>Из чего состоит средний кадр (${F(total,1)} мс)</h3><div class="budget">${seg.filter(s=>s[0]>0).map(([v,c,l])=>`<div style="width:${v/total*100}%;background:${c}" data-tip="${esc(l+": "+F(v,2)+" ms ("+F(v/total*100,1)+" %)")}">${F(v,1)} ms</div>`).join("")}</div>`;
      h+=`<div style="margin-top:4px">${legend(seg.map(([v,c,l])=>[c,l+" "+F(v/total*100,0)+"%"]))}</div><div class="tiny">Если серая часть большая, а остальные маленькие, упор не в моды, а в отрисовку или видеокарту.</div>`;
    }
  }
  const tl=D.timeline, ms=D.frameMs, last=tl.length?tl[tl.length-1][0]:0;
  if(ms.length){
    const sorted=ms.slice().sort((a,b)=>a-b), cap=Math.max(20, sorted[Math.min(sorted.length-1,Math.floor(sorted.length*0.995))]*1.1);
    const avg=ms.reduce((a,b)=>a+b,0)/ms.length;
    h+=chart(`Время каждого кадра, мс (${ms.length} кадров; жёлтые - вдвое дольше среднего, красные - больше 100 мс, белая полоска сверху - кадр выше шкалы)`, cap, D.frameT.length?D.frameT[D.frameT.length-1]:0, ms.length,
      {key:i=>ms[i], draw:(i,x,w,Y,top)=>{ const v=ms[i], c=v>100?"var(--awful)":v>avg*2?"var(--warn)":"var(--frame)";
        return rect(x,w,Y(0),Y(v),c)+(v>top?rect(x,w,Y(top),Y(top)+3,"var(--ink)"):""); }},
      [[16.67,"var(--tick)","16.7 ms = 60 FPS",true],[33.3,"var(--soft)","33.3 ms = 30 FPS"]],
      i=>`Кадр ${i+1}: ${F(ms[i],1)} мс (на ${F(D.frameT[i]||0,2)} с записи)`);
  } else if(tl.length){
    h+=chart("Время кадра по секундам, мс: серое - среднее, оранжевое - худший кадр", Math.max(20, Math.max(...tl.map(s=>s[4]))*1.05), last, tl.length,
      {key:i=>tl[i][4], draw:(i,x,w,Y)=>rect(x,w,Y(0),Y(tl[i][4]),"rgba(230,148,102,.45)")+rect(x,w,Y(0),Y(tl[i][3]),"var(--frame)")},
      [[16.67,"var(--tick)","16.7 ms = 60 FPS",true],[33.3,"var(--soft)","33.3 ms = 30 FPS"]], i=>secondText(tl[i]));
  }
  if(tl.length){
    h+=chart("Тиков за каждую секунду", Math.max(60, Math.max(...tl.map(s=>s[1])))*1.05, last, tl.length,
      {key:i=>-tl[i][1], draw:(i,x,w,Y)=>rect(x,w,Y(0),Y(tl[i][1]),"var(--tickf)")},
      [[60,"var(--soft)","60 TPS = 1x"]], i=>secondText(tl[i]));
    h+=chart("На что ушла каждая секунда, мс", Math.max(100, Math.max(...tl.map(s=>Math.max(s[6],s[5])+s[7]))*1.05), last, tl.length,
      {key:i=>tl[i][6]+tl[i][7], draw:(i,x,w,Y)=>{ const s=tl[i], tk=s[5], up=Math.max(0,s[6]-s[5]);
        let g=rect(x,w,Y(0),Y(tk),"var(--tickf)")+rect(x,w,Y(tk),Y(tk+up),"var(--updf)")+rect(x,w,Y(tk+up),Y(tk+up+s[7]),"var(--guif)");
        if(s[10]>0) g+=rect(x,w,4,8,"var(--awful)"); return g; }},
      [[1000,"var(--soft)","1000 ms = вся секунда"]], i=>secondText(tl[i]),
      [["var(--tickf)","тики"],["var(--updf)","логика кадра"],["var(--guif)","интерфейс"],["var(--awful)","полная сборка мусора (GC2)"]]);
  }
  if(D.context.length) h+=`<h3>Состояние игры в начале записи</h3><div class="ctx">${D.context.map(c=>`<div>${esc(c)}</div>`).join("")}</div>`;
  body.innerHTML = h || `<div class="empty">В этом отчёте нет таких данных.</div>`;
}

setTab(D.mods.length ? "mods" : "methods");
</script>
</body></html>
"""


def main(argv):
    if len(argv) < 2:
        print(__doc__)
        return 2
    arg = argv[1]
    d = arg if os.path.isdir(arg) else os.path.dirname(os.path.abspath(arg))
    if not os.path.isfile(os.path.join(d, "methods.csv")):
        print("methods.csv not found in: %s" % d)
        return 1
    out = argv[2] if len(argv) > 2 else os.path.join(d, "report-tree.html")
    html, data = build(d)
    with io.open(out, "w", encoding="utf-8") as f:
        f.write(html)
    print("OK: %d mods, %d methods, %d defs, %d s timeline, %d frames -> %s"
          % (len(data["mods"]), len(data["methods"]), len(data["defs"]), len(data["timeline"]), len(data["frameMs"]), out))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
