// Observe the unclipped Markdown so wrapping and font changes update the disclosure.
customElements.define("scenario-description", class extends HTMLElement {
    connectedCallback() {
        requestAnimationFrame(() => {
            if (!this.isConnected) return;
            const copy = this.querySelector(".description-copy");
            const button = this.querySelector("button");
            this.observer = new ResizeObserver(() => {
                if (!this.hasAttribute("expanded"))
                    this.toggleAttribute("overflowing", copy.scrollHeight > copy.clientHeight + 1);
            });
            this.observer.observe(copy.firstElementChild);
            button.onclick = () => {
                const expanded = this.toggleAttribute("expanded");
                button.setAttribute("aria-expanded", String(expanded));
                button.textContent = expanded ? "Show less" : "Show more";
            };
        });
    }

    disconnectedCallback() {
        this.observer?.disconnect();
    }
});
