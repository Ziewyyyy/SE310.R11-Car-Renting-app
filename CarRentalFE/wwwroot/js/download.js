window.downloadRentoFile = async (fileName, stream, mediaType) => {
    const blob = new Blob([await stream.arrayBuffer()], { type: mediaType });
    const url = URL.createObjectURL(blob);
    const link = document.createElement("a");
    link.href = url;
    link.download = fileName;
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
};


// Only used after an authorized API download. The URL belongs to this browser
// session, never the API or a public storage bucket.
window.createRentoPreviewUrl = async (stream, mediaType) => {
    if (!["image/png", "image/jpeg", "application/pdf"].includes(mediaType)) {
        throw new Error("Unsupported preview type");
    }
    const blob = new Blob([await stream.arrayBuffer()], { type: mediaType });
    return URL.createObjectURL(blob);
};

window.revokeRentoPreviewUrl = (url) => URL.revokeObjectURL(url);
