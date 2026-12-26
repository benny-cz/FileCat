"use strict";

const canonical = document.querySelector('link[rel="canonical"]');
const main = document.querySelector("main");
if (canonical && main) {
  const status = document.createElement("div");
  status.className = "heading-link-status";
  status.setAttribute("role", "status");
  main.after(status);
  let clearStatus;

  for (const heading of main.querySelectorAll("h1, :is(h2,h3,h4,h5,h6)[id]")) {
    const url = new URL(canonical.href);
    if (heading.tagName !== "H1") {
      url.hash = heading.id;
    }

    const button = document.createElement("button");
    button.type = "button";
    button.className = "heading-link";
    button.title = "Copy link";
    button.setAttribute("aria-label", `Copy link to ${heading.textContent.trim()}`);
    button.innerHTML = '<svg aria-hidden="true" width="18" height="18" viewBox="0 0 24 24" ' +
      'fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round">' +
      '<path d="M10 13a5 5 0 0 0 7.5.5l3-3a5 5 0 0 0-7.1-7.1l-1.7 1.7"/>' +
      '<path d="M14 11a5 5 0 0 0-7.5-.5l-3 3a5 5 0 0 0 7.1 7.1l1.7-1.7"/></svg>';
    button.addEventListener("click", async () => {
      try {
        await navigator.clipboard.writeText(url.href);
        status.textContent = "Link copied";
        clearTimeout(clearStatus);
        clearStatus = setTimeout(() => { status.textContent = ""; }, 2500);
      } catch {
        window.prompt("Copy this link", url.href);
      }
    });
    heading.append(button);
  }
}
