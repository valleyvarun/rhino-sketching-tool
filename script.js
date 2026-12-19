"use strict";

async function showReleaseVersion() {
  const label = document.querySelector("[data-release-version]");
  if (!label) return;
  try {
    const response = await fetch("release.version.txt", { cache: "no-cache" });
    if (!response.ok) return;
    const version = (await response.text()).trim();
    if (!/^\d+\.\d+\.\d+(?:-[\w.-]+)?$/.test(version)) return;
    const display = "v" + version.replace(/^(\d+\.\d+)\.0$/, "$1");
    label.textContent = display;
    label.hidden = false;
    const link = label.closest("a");
    link.setAttribute("aria-label", `Download Crayon ${display} for Windows`);
    // Keep the filename stable, but don't reuse a cached installer across releases.
    const download = new URL(link.href);
    download.searchParams.set("v", version);
    link.href = download.href;

    // A rebuilt installer can keep its release number. Use its checksum to distinguish builds.
    const checksum = await fetch("wizard/dist/CrayonSetup.sha256", { cache: "no-cache" });
    if (!checksum.ok) return;
    const match = (await checksum.text()).trim().match(/^([a-f0-9]{64})[ \t]+CrayonSetup\.exe$/i);
    if (!match) return;
    download.searchParams.set("build", match[1].slice(0, 16).toLowerCase());
    link.href = download.href;
  } catch {
    // Keep the original link or the versioned link if either metadata request fails.
  }
}

showReleaseVersion();

const downloadsApi = "https://ceejkfaygodqzzxcvwkk.supabase.co/rest/v1";
const downloadsKey = "sb_publishable_KsNEFYPZZAjv_PydecVitw_Mrn0UWdm";
let countRequest = 0;

async function showDownloadCount() {
  const label = document.querySelector(".download-count");
  const request = ++countRequest;
  try {
    const response = await fetch(downloadsApi + "/rpc/crayon_download_total", {
      headers: { apikey: downloadsKey },
      cache: "no-store",
    });
    if (!response.ok) return;
    const count = await response.json();
    if (!Number.isSafeInteger(count) || count < 0 || request !== countRequest) return;
    label.textContent = `${count.toLocaleString()} ${count === 1 ? "download" : "downloads"} so far`;
    label.hidden = false;
  } catch {
    // Keep the last known total if the tracker is unavailable.
  }
}

function recordDownload() {
  fetch(downloadsApi + "/downloads", {
    method: "POST",
    headers: {
      apikey: downloadsKey,
      "Content-Type": "application/json",
      Prefer: "return=minimal",
    },
    body: JSON.stringify({ downloaded_at: new Date().toISOString() }),
    credentials: "omit",
    keepalive: true,
  }).then((response) => {
    if (response.ok) showDownloadCount();
    else console.warn("Download tracking returned HTTP", response.status);
  }).catch(() => console.warn("Download tracking could not reach Supabase."));
}

for (const link of document.querySelectorAll(".download-buttons a[download]")) {
  link.addEventListener("click", recordDownload);
  link.addEventListener("auxclick", (event) => {
    if (event.button === 1) recordDownload();
  });
}

// Play videos on the visible slide and pause them when another slide is shown.
const slides = document.querySelectorAll(".slide");
document.querySelectorAll("video[data-playback-rate]").forEach((video) => {
  const rate = Number(video.dataset.playbackRate);
  if (Number.isFinite(rate) && rate > 0) {
    video.defaultPlaybackRate = rate;
    video.playbackRate = rate;
  }
});
const slideObserver = new IntersectionObserver((entries) => {
  for (const entry of entries) {
    if (entry.isIntersecting && entry.target.classList.contains("download-slide")) showDownloadCount();
    for (const video of entry.target.querySelectorAll("video")) {
      if (entry.isIntersecting) {
        video.play().catch(() => {
          // Ignore autoplay restrictions without interrupting the presentation.
        });
      } else {
        video.pause();
      }
    }
  }
}, { root: document.querySelector("main"), threshold: 0.5 });

slides.forEach((slide) => slideObserver.observe(slide));

const presentation = document.querySelector("main");

document.addEventListener("keydown", (event) => {
  const direction = {
    ArrowRight: 1,
    ArrowDown: 1,
    ArrowLeft: -1,
    ArrowUp: -1,
  }[event.key];

  if (!direction || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
  if (event.target.closest("input, textarea, select, [contenteditable]:not([contenteditable='false']), [role='slider']")) return;

  event.preventDefault();
  if (event.repeat || !slides.length) return;

  const top = presentation.getBoundingClientRect().top;
  let currentIndex = 0;
  let nearestDistance = Infinity;

  slides.forEach((slide, index) => {
    const distance = Math.abs(slide.getBoundingClientRect().top - top);
    if (distance < nearestDistance) {
      nearestDistance = distance;
      currentIndex = index;
    }
  });

  const nextIndex = Math.max(0, Math.min(slides.length - 1, currentIndex + direction));
  presentation.scrollTo({
    top: presentation.scrollTop + slides[nextIndex].getBoundingClientRect().top - top,
    behavior: "instant",
  });
});
