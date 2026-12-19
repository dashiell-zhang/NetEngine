customElements.define('observation-splitter', class ObservationSplitter extends HTMLElement {
    static detailWidths = new WeakMap();
    observer = new ResizeObserver(() => this.layout());

    connectedCallback() {
        this.explorer = this.closest('.observability-explorer');
        this.drawer = this.hasAttribute('data-drawer-edge') ? this.closest('.ant-drawer-content-wrapper') : null;
        this.workspace = this.drawer?.parentElement ?? this.parentElement;
        this.drawerHost = this.drawer ? this.workspace.parentElement : null;
        this.observer.observe(this.workspace);
        if (this.drawer) this.observer.observe(this.drawer);
        this.onpointerdown = event => {
            if (!event.isPrimary || event.button !== 0) return;
            this.setPointerCapture(event.pointerId);
            if (this.drawer) this.drawer.style.transitionProperty = 'transform, box-shadow';
            this.grabOffset = event.clientX - this.getBoundingClientRect().left;
        };
        this.onlostpointercapture = () => this.drawer?.style.removeProperty('transition-property');
        this.onpointermove = event => {
            if (!this.hasPointerCapture(event.pointerId)) return;
            this.layout(event.clientX - this.grabOffset - this.workspace.getBoundingClientRect().left);
        };
        this.ondblclick = () => {
            if (this.drawer) this.drawerHost.style.removeProperty('--trace-drawer-width');
            else ObservationSplitter.detailWidths.delete(this.explorer);
            this.layout();
        };
        this.onkeydown = event => {
            const width = this.drawer ? this.workspace.clientWidth - this.drawer.offsetWidth : this.previousElementSibling.offsetWidth;
            const targets = { ArrowLeft: width - 16, ArrowRight: width + 16, Home: 0, End: Infinity };
            if (!Object.hasOwn(targets, event.key)) return;
            event.preventDefault();
            this.layout(targets[event.key]);
        };
    }

    disconnectedCallback() {
        this.observer.disconnect();
    }

    layout(mainWidth) {
        if (!this.offsetWidth) return;
        const workspace = this.workspace;
        if (this.drawer) {
            const minimum = Number(this.dataset.minDetail);
            const maximum = workspace.clientWidth;
            if (mainWidth !== undefined) {
                const width = Math.min(maximum, Math.max(minimum, Math.round(maximum - mainWidth)));
                this.drawerHost.style.setProperty('--trace-drawer-width', `${width}px`);
            }
            this.setAttribute('aria-valuemin', minimum);
            this.setAttribute('aria-valuemax', maximum);
            this.setAttribute('aria-valuenow', this.drawer.offsetWidth);
            return;
        }
        const available = workspace.clientWidth - this.offsetWidth;
        const minimum = 440;
        const maximum = available - Number(this.dataset.minDetail);
        const clamp = width => Math.min(maximum, Math.max(minimum, Math.round(width)));
        const widths = ObservationSplitter.detailWidths;
        if (mainWidth !== undefined) widths.set(this.explorer, available - clamp(mainWidth));
        const detailWidth = widths.get(this.explorer);
        if (detailWidth === undefined) {
            workspace.style.removeProperty('--detail-width');
            mainWidth = this.previousElementSibling.offsetWidth;
        } else {
            mainWidth = clamp(available - detailWidth);
            workspace.style.setProperty('--detail-width', `${available - mainWidth}px`);
        }
        this.setAttribute('aria-valuemin', minimum);
        this.setAttribute('aria-valuemax', maximum);
        this.setAttribute('aria-valuenow', mainWidth);
    }
});