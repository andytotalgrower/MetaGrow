window.metaGrowReportSharing = {
    // Use the existing fragment token only for a share. Each click goes back through the API's access checks.
    attachment: async function (path, shared, filename, preview) {
        const options = shared ? { method: "POST", headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ token: this.getFragmentToken() }) } : {};
        const response = await fetch(path, { ...options, cache: "no-store", redirect: "error" });
        if (!response.ok) throw new Error("Document unavailable");
        const blob = await response.blob();
        if (preview && blob.type !== "application/pdf") throw new Error("Invalid PDF");
        const url = URL.createObjectURL(blob);
        if (preview) return url;
        const link = document.createElement("a");
        link.href = url;
        link.download = filename;
        document.body.appendChild(link);
        link.click();
        link.remove();
        window.setTimeout(() => URL.revokeObjectURL(url), 60000);
        return null;
    },
    getFragmentToken: function () {
        return window.location.hash.length > 1
            ? decodeURIComponent(window.location.hash.substring(1))
            : "";
    },
    copyText: async function (value) {
        await navigator.clipboard.writeText(value);
    },
    renderQr: function (elementId, value) {
        const element = document.getElementById(elementId);
        if (!element || !window.QRCode) return false;
        element.innerHTML = "";
        new QRCode(element, { text: value, width: 240, height: 240 });
        return true;
    },
    downloadQr: function (elementId, fileName) {
        const element = document.getElementById(elementId);
        const canvas = element ? element.querySelector("canvas") : null;
        const image = element ? element.querySelector("img") : null;
        const source = canvas ? canvas.toDataURL("image/png") : image ? image.src : null;
        if (!source) return false;
        const link = document.createElement("a");
        link.href = source;
        link.download = fileName;
        document.body.appendChild(link);
        link.click();
        link.remove();
        return true;
    }
};
