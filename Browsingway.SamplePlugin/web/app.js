const element = id => document.getElementById(id);
const framerates = [];

// Messages of the plugin
window.addEventListener("browsingway", e => {
	const message = e.detail;
	switch (message.type) {
		case "state":
			element("clicks").textContent = message.clicks;
			element("color").value = message.color;
			setColor(message.color);
			break;
		case "framerate":
			framerates.push(message.value);
			if (framerates.length > 50) framerates.shift();
			drawFramerates();
			break;
	}
});

// Messages to the plugin
element("click").addEventListener("click", () => browsingway.postMessage({ type: "click" }));
element("color").addEventListener("input", e => {
	setColor(e.target.value);
	browsingway.postMessage({ type: "color", value: e.target.value });
});

function setColor(color) {
	document.documentElement.style.setProperty("--color", color);
}

function drawFramerates() {
	const max = Math.max(...framerates, 60) * 1.1;
	element("framerate").textContent = Math.round(framerates.at(-1));
	document.querySelector("polyline").setAttribute("points", framerates.map((f, i) => `${i * 100 / 49},${40 - f / max * 40}`).join(" "));
}