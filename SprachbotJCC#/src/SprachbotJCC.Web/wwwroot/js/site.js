(function () {
	const ready = (callback) => {
		if (document.readyState === "loading") {
			document.addEventListener("DOMContentLoaded", callback);
			return;
		}

		callback();
	};

	const initAutoDismissAlerts = () => {
		document.querySelectorAll("[data-autodismiss='true']").forEach((element) => {
			window.setTimeout(() => {
				element.classList.add("show");
			}, 30);

			window.setTimeout(() => {
				element.classList.remove("show");
				element.classList.add("fade");
				window.setTimeout(() => element.remove(), 250);
			}, 4500);
		});
	};

	const initCopyButtons = () => {
		document.querySelectorAll("[data-copy-target]").forEach((button) => {
			button.addEventListener("click", async () => {
				const selector = button.getAttribute("data-copy-target");
				if (!selector) {
					return;
				}

				const target = document.querySelector(selector);
				if (!target) {
					return;
				}

				const value = target.value ?? target.textContent ?? "";
				try {
					await navigator.clipboard.writeText(String(value).trim());
					const label = button.getAttribute("data-copy-label") ?? "Copied";
					const previous = button.textContent;
					button.textContent = label;
					window.setTimeout(() => {
						button.textContent = previous;
					}, 1400);
				} catch {
					button.classList.add("text-danger");
				}
			});
		});
	};

	const initFilterableTables = () => {
		document.querySelectorAll("[data-table-filter]").forEach((input) => {
			const selector = input.getAttribute("data-table-filter");
			if (!selector) {
				return;
			}

			const table = document.querySelector(selector);
			if (!table) {
				return;
			}

			input.addEventListener("input", () => {
				const query = input.value.trim().toLowerCase();
				table.querySelectorAll("tbody tr").forEach((row) => {
					const text = row.textContent?.toLowerCase() ?? "";
					row.style.display = text.includes(query) ? "" : "none";
				});
			});
		});
	};

	const initScrollAffordances = () => {
		document.querySelectorAll("[data-scroll-to]").forEach((trigger) => {
			trigger.addEventListener("click", (event) => {
				const selector = trigger.getAttribute("data-scroll-to");
				if (!selector) {
					return;
				}

				const target = document.querySelector(selector);
				if (!target) {
					return;
				}

				event.preventDefault();
				target.scrollIntoView({ behavior: "smooth", block: "start" });
			});
		});
	};

	ready(() => {
		initAutoDismissAlerts();
		initCopyButtons();
		initFilterableTables();
		initScrollAffordances();
	});
})();
