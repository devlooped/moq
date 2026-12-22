import * as Plot from "https://cdn.jsdelivr.net/npm/@observablehq/plot@0.6.17/+esm";
import { csvParse } from "https://cdn.jsdelivr.net/npm/d3-dsv@3.0.1/+esm";

const names = { Moq: "Moq 5", "Moq.v4": "Moq 4" };
const format = new Intl.NumberFormat("en-US", { maximumFractionDigits: 3 });

const ink = "var(--lunet-color-foreground)";
const paper = "var(--lunet-color-surface-1)";
const style = { background: "transparent", color: ink, fontFamily: "inherit", fontSize: "12px" };
const fill = row => row.library === "Moq 5" ? "var(--moq-gold)" : "var(--lunet-color-cyan)";

function summarize(samples, phase, key) {
    const bytes = key.endsWith("Bytes");
    const scale = bytes ? 1048576 : 1;
    const groups = new Map();
    for (const row of samples) {
        if (row.Metric !== phase) continue;
        const library = names[row.Library] ?? row.Library;
        if (!groups.has(library)) groups.set(library, []);
        groups.get(library).push(Number(row[key]));
    }

    return Array.from(groups, ([library, values]) => {
        const sorted = [...values].sort((a, b) => a - b);
        const median = sorted[Math.floor(sorted.length / 2)];
        return {
            library, values: values.map(value => value / scale), median: median / scale,
            low: sorted[0] / scale, high: sorted.at(-1) / scale,
            label: format.format(median / scale),
            tip: [library, ...values.map((value, i) =>
                `Run ${i + 1}   ${format.format(value)} ${bytes ? "bytes" : "ms"}`)].join("\n")
        };
    }).sort((a, b) => a.median - b.median);
}

function observeWidth(chart, draw) {
    let lastWidth;
    new ResizeObserver(() => {
        if (chart.clientWidth === lastWidth) return;
        lastWidth = chart.clientWidth;
        draw();
    }).observe(chart);
}

function tradeoffs(samples) {
    const panel = document.getElementById("tradeoffs");
    const chart = document.createElement("div");
    const builds = summarize(samples, "Warm build", "WallMs");
    const memory = summarize(samples, "Total", "AllocatedBytes");
    const rows = summarize(samples, "Total", "WallMs").map(({ library, median }) => {
        const build = builds.find(row => row.library === library).median / 1000;
        const mib = memory.find(row => row.library === library).median;
        return {
            library, build, runtime: median, mib,
            tip: [library, format.format(build) + " s to build", median + " ms to run",
                format.format(mib) + " MiB allocated"].join("\n")
        };
    });

    panel.replaceChildren(chart);
    const midpoint = Math.max(...rows.map(row => row.runtime)) / 2;
    observeWidth(chart, () => {
        const position = { x: "runtime", y: "build" };
        const label = { ...position, text: "library", fontWeight: 600, stroke: paper, fill: ink };
        chart.replaceChildren(Plot.plot({
            width: chart.clientWidth, height: 365, style,
            marginLeft: 36, marginRight: 26, marginTop: 35, marginBottom: 48,
            ariaLabel: "Median runtime, build time after one edit and managed allocations by library",
            x: { label: "Batch runtime (ms)", grid: true, zero: true, ticks: 4, nice: true },
            y: { label: "Edited build (s)", grid: true, zero: true, ticks: 6, nice: true },
            r: { range: [0, chart.clientWidth < 460 ? 12 : 19] },
            marks: [
                Plot.dot(rows, { ...position, r: "mib", fill, fillOpacity: 0.7, stroke: ink }),
                Plot.text(rows.filter(row => row.runtime < midpoint), { ...label, textAnchor: "start", dx: 15 }),
                Plot.text(rows.filter(row => row.runtime >= midpoint), { ...label, textAnchor: "end", dx: -24 }),
                Plot.tip(rows, Plot.pointer({ ...position, title: "tip", fill: paper, stroke: ink }))
            ]
        }));
    });
}

function selector(parent, title, options) {
    const label = document.createElement("label");
    label.textContent = title;
    const select = document.createElement("select");
    select.className = "form-select form-select-sm";
    for (const [value, text] of Object.entries(options)) select.add(new Option(text, value));
    label.append(select);
    parent.append(label);
    return select;
}

function explorer(samples, id, phases, measures) {
    const panel = document.getElementById(id);
    const controls = document.createElement("div");
    controls.className = "controls";
    const phase = selector(controls, id === "runtime" ? "Phase" : "Build", phases);
    const measure = selector(controls, "Measure", measures);
    const chart = document.createElement("div");
    const note = document.createElement("p");
    note.className = "visually-hidden";
    note.setAttribute("aria-live", "polite");

    function draw() {
        const key = measure.value;
        const unit = key.endsWith("Bytes") ? "MiB" : "ms";

        const rows = summarize(samples, phase.value, key);
        const dots = rows.flatMap(row => row.values.map(value => ({ library: row.library, value })));
        const width = chart.clientWidth;
        const compact = width < 460;

        const title = `${phases[phase.value]} · ${measures[key]} (${unit})`;
        const plot = Plot.plot({
            width, height: 288,
            marginTop: 18, marginBottom: 38, marginLeft: compact ? 4 : 100, marginRight: compact ? 10 : 84,
            ariaLabel: title,
            style,
            x: {
                label: unit, grid: true, ticks: compact ? 3 : 5,
                domain: [0, Math.max(...rows.map(row => row.high)) * 1.05 || 1]
            },
            y: { domain: rows.map(row => row.library), axis: null, padding: 0.35 },
            marks: [
                Plot.barX(rows, {
                    x: "median", y: "library", ry: 4, insetTop: 11, insetBottom: 1,
                    fill,
                    fillOpacity: row => row.library === "Moq 5" ? 1 : 0.6
                }),
                Plot.ruleY(rows, { y: "library", x1: "low", x2: "high", dy: 5, stroke: ink }),
                Plot.dot(dots, { x: "value", y: "library", dy: 5, fill: paper, stroke: ink, r: 3 }),
                Plot.text(rows, {
                    y: "library", text: "library", fontWeight: 600, frameAnchor: "left",
                    textAnchor: compact ? "start" : "end", dx: compact ? 0 : -10, dy: compact ? -13 : 5
                }),
                Plot.text(rows, {
                    y: "library", text: "label", frameAnchor: "right", textAnchor: "end",
                    dx: compact ? 0 : 83, dy: compact ? -13 : 5, fontWeight: 600, fill: ink
                }),
                Plot.tip(rows, Plot.pointerY({
                    x: "median", y: "library", title: "tip", fill: paper, stroke: ink, maxRadius: Infinity
                }))
            ]
        });
        chart.replaceChildren(plot);
        note.textContent = title + " · " + rows.map(row => row.library + " " + row.label).join("  /  ");
    }

    panel.replaceChildren(controls, chart, note);
    controls.addEventListener("change", draw);
    observeWidth(chart, draw);
}

// Keep the Markdown results and CSV link usable if scripts or the CDN are unavailable.
const response = await fetch(new URL("../data/samples.csv", import.meta.url));
if (response.ok) {
    const samples = csvParse(await response.text());
    tradeoffs(samples);
    explorer(samples, "runtime",
        { Total: "Whole batch", Create: "Create", Setup: "Set up", Invoke: "Invoke", Verify: "Verify" },
        { WallMs: "Elapsed time", AllocatedBytes: "Managed allocations" });
    explorer(samples, "build",
        { "Cold rebuild": "Cold rebuild", "Warm build": "After one edit", "No-change build": "No changes" },
        { WallMs: "Elapsed time", CompilerMs: "Compiler time", AssemblyBytes: "Assembly size" });
}
