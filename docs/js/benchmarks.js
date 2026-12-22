import * as Plot from "https://cdn.jsdelivr.net/npm/@observablehq/plot@0.6.17/+esm";
import { csvParse } from "https://cdn.jsdelivr.net/npm/d3-dsv@3.0.1/+esm";

const names = { Moq: "Moq 5", "Moq.v4": "Moq 4" };
const format = new Intl.NumberFormat("en-US", { maximumFractionDigits: 3 });
const percent = new Intl.NumberFormat("en-US", { style: "percent", maximumFractionDigits: 1, signDisplay: "exceptZero" });
const ink = "var(--lunet-color-foreground)";
const paper = "var(--lunet-color-surface-1)";
const style = { background: "transparent", color: ink, fontFamily: "inherit", fontSize: "12px" };
const colors = {
    "Moq 5": "var(--moq-gold)",
    "Moq 4": "var(--lunet-color-cyan)",
    "TUnit.Mocks": "var(--chart-indigo)",
    NSubstitute: "var(--lunet-color-magenta)",
    FakeItEasy: "var(--chart-blue)"
};
const fill = row => colors[row.library] ?? "var(--moq-muted)";

function element(tag, className, text) {
    const node = document.createElement(tag);
    node.className = className;
    if (text) node.textContent = text;
    return node;
}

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

    const header = element("div", "chart-header");
    header.append(element("strong", "", "Build and runtime medians"),
        element("span", "", "Hover or tap a circle for exact values"));
    const legend = element("div", "chart-legend");
    panel.replaceChildren(header, legend, chart);

    // The rightmost pair is close together. Put their labels on opposite sides.
    const slowest = Math.max(...rows.map(row => row.runtime));
    const largest = Math.max(...rows.map(row => row.mib));
    const labelRight = row => row.runtime < slowest / 2 || row.runtime === slowest;
    observeWidth(chart, () => {
        const width = chart.clientWidth;
        const radius = Math.min(20, width / 32);
        const size = mib => radius * Math.sqrt(mib / largest);
        legend.replaceChildren();
        for (const mib of [10, 50, 200]) {
            const item = element("span", "bubble", mib + " MiB");
            item.style.setProperty("--diameter", size(mib) * 2 + "px");
            legend.append(item);
        }
        const position = { x: "runtime", y: "build" };
        const detail = width >= 560;
        chart.replaceChildren(Plot.plot({
            width, height: 330, style,
            marginLeft: 32, marginRight: 68 + radius, marginTop: 34, marginBottom: 46,
            ariaLabel: "Median runtime, build time after one edit and managed allocations by library",
            x: { label: "Batch runtime (ms)", grid: true, zero: true, ticks: width < 400 ? 3 : 5, nice: true },
            y: { label: "Build after one edit (s)", grid: true, zero: true, ticks: 6, nice: true },
            r: { range: [0, radius] },
            marks: [
                Plot.dot(rows, {
                    ...position, r: "mib", fill, fillOpacity: 0.85,
                    stroke: row => row.library === "Moq 5" ? "var(--lunet-color-blue)" : fill(row)
                }),
                rows.map(row => {
                    const offset = size(row.mib) + 6;
                    const right = labelRight(row);
                    const label = {
                        ...position, fill: ink, stroke: paper, textAnchor: right ? "start" : "end",
                        dx: right ? offset : -offset
                    };
                    // Lift the penultimate label clear of the circle below it.
                    const dy = row === rows.at(-2) ? -12 : 0;
                    const name = Plot.text([row], { ...label, text: "library", fontWeight: 600, dy: detail ? dy - 9 : 0 });
                    if (!detail) return name;
                    return [
                        name,
                        Plot.text([row], {
                            ...label, text: d => d.runtime.toFixed(2) + " ms", dy: dy + 9,
                            fontSize: 11, fill: "var(--moq-muted)"
                        })
                    ];
                }),
                Plot.tip(rows, Plot.pointer({ ...position, title: "tip", fill: paper, stroke: ink }))
            ]
        }));
    });
}

function selector(parent, name, title, options) {
    const group = element("div", "chart-options");
    group.setAttribute("role", "radiogroup");
    group.setAttribute("aria-label", title);
    group.append(element("span", "", title));
    for (const [value, text] of Object.entries(options)) {
        const label = document.createElement("label");
        const radio = element("input", "visually-hidden");
        radio.type = "radio";
        radio.name = name;
        radio.value = value;
        label.append(radio, element("span", "", text));
        group.append(label);
    }
    group.querySelector("input").checked = true;
    parent.append(group);
    return () => group.querySelector(":checked").value;
}

function explorer(samples, id, phases, measures) {
    const panel = document.getElementById(id);
    const header = element("div", "chart-header");
    const title = document.createElement("strong");
    const comparison = element("span", "chart-comparison");
    header.append(title, comparison);
    const controls = element("div", "chart-controls");
    const phase = selector(controls, id + "-phase", id === "runtime" ? "Phase" : "Build", phases);
    const measure = selector(controls, id + "-measure", "Measure", measures);
    const legend = element("div", "chart-legend");
    const hint = document.createElement("span");
    legend.append(element("span", "median", "Median"), element("span", "sample", "Individual runs"), hint);
    const chart = document.createElement("div");
    const note = element("p", "visually-hidden");
    note.setAttribute("aria-live", "polite");

    function draw() {
        const key = measure();
        const selectedPhase = phase();
        const rows = summarize(samples, selectedPhase, key);
        const dots = rows.flatMap(row => row.values.map(value => ({ library: row.library, value })));
        const width = chart.clientWidth;
        const compact = width < 480;
        const max = Math.max(...rows.map(row => row.high));
        const unit = key.endsWith("Bytes") ? "MiB" : max >= 1000 ? "s" : "ms";
        const valueLabel = value => format.format(unit === "s" ? value / 1000 : value) + " " + unit;
        title.textContent = phases[selectedPhase] + " · " + measures[key];
        const current = rows.find(row => row.library === "Moq 5").median;
        const previous = rows.find(row => row.library === "Moq 4").median;
        comparison.hidden = !previous;
        comparison.textContent = previous ? "Moq 5 vs Moq 4 · " + percent.format(current / previous - 1) : "";
        comparison.classList.toggle("lower", current < previous);
        hint.textContent = key === "CompilerMs" && !max ? "Compiler skipped" : "Lower is better";

        const plot = Plot.plot({
            width, height: compact ? 310 : 270,
            marginTop: 8, marginBottom: 32, marginLeft: compact ? 6 : 99, marginRight: compact ? 24 : 104,
            ariaLabel: title.textContent,
            style,
            x: {
                label: null, grid: max > 0, ticks: compact ? 3 : 5, tickSize: 0,
                tickFormat: value => value ? valueLabel(value) : "0", axis: max ? "bottom" : null,
                domain: [0, max * 1.08 || 1]
            },
            y: { domain: rows.map(row => row.library), axis: null, padding: 0.4 },
            marks: [
                Plot.barX(rows, {
                    x: "median", y: "library", ry: 4, insetTop: compact ? 14 : 3, insetBottom: 3, fill
                }),
                Plot.ruleY(rows, { y: "library", x1: "low", x2: "high", dy: compact ? 6 : 0, stroke: ink }),
                Plot.dot(dots, { x: "value", y: "library", dy: compact ? 6 : 0, fill: paper, stroke: ink, r: 3 }),
                Plot.text(rows, {
                    y: "library", text: "library", fontWeight: 600, frameAnchor: "left",
                    textAnchor: compact ? "start" : "end", dx: compact ? 0 : -10, dy: compact ? -15 : 0
                }),
                Plot.text(rows, {
                    y: "library", text: row => valueLabel(row.median), frameAnchor: "right", textAnchor: "end",
                    dx: compact ? 18 : 103, dy: compact ? -15 : 0, fontWeight: 600, fontFamily: "var(--bs-font-monospace)"
                }),
                Plot.tip(rows, Plot.pointerY({
                    x: "median", y: "library", title: "tip", fill: paper, stroke: ink, maxRadius: Infinity
                }))
            ]
        });
        chart.replaceChildren(plot);
        note.textContent = [title.textContent, comparison.textContent, ...rows.map(row =>
            row.library + " " + valueLabel(row.median))].join(" · ");
    }

    panel.replaceChildren(header, controls, legend, chart, note);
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
