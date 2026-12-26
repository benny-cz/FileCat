"use strict";

fetch("/download/counter.php", { cache: "no-store", credentials: "omit" })
  .then((response) => {
    if (!response.ok) throw new Error("counts unavailable");
    return response.json();
  })
  .then((counts) => {
    for (const cell of document.querySelectorAll("[data-count-id]")) {
      const count = counts[cell.dataset.countId];
      if (Number.isSafeInteger(count) && count >= 0) {
        cell.textContent = count.toLocaleString("en-US");
      }
    }
  })
  .catch(() => {
    // The dash remains visible when counts are temporarily unavailable.
  });
