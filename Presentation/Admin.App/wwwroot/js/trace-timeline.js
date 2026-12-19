customElements.define('trace-timeline', class TraceTimeline extends HTMLElement {
    connectedCallback() {
        this.onpointerdown = event => {
            this.dragged = false;
            if (event.pointerType !== 'mouse' || ![0, 2].includes(event.button) || this.scrollWidth <= this.clientWidth) return;
            const bounds = this.getBoundingClientRect();
            const label = this.querySelector('.ruler .label');
            if (event.clientX < label.getBoundingClientRect().right || event.clientX >= bounds.left + this.clientWidth ||
                event.clientY >= bounds.top + this.clientHeight) return;

            const start = event.clientX;
            const scroll = this.scrollLeft;
            event.target.setPointerCapture(event.pointerId);
            this.onpointermove = move => {
                if (move.pointerId !== event.pointerId) return;
                const distance = move.clientX - start;
                if (!this.dragged && Math.abs(distance) < 4) return;
                if (!this.dragged) {
                    this.dragged = true;
                    this.setAttribute('data-panning', '');
                }
                this.scrollLeft = scroll - distance;
            };
        };
        this.onlostpointercapture = () => {
            this.onpointermove = null;
            this.removeAttribute('data-panning');
        };
        this.oncontextmenu = event => {
            if (event.button === 2 && (this.onpointermove || this.dragged)) event.preventDefault();
        };
        this.onclick = event => {
            if (this.dragged && event.detail > 0) event.stopPropagation();
        };
    }
});