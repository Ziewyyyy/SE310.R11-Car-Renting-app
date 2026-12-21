window.downloadRentoFile = async (fileName, stream, mediaType) => {
    const blob = new Blob([await stream.arrayBuffer()], { type: mediaType });
    const url = URL.createObjectURL(blob);
    const link = document.createElement("a");
    link.href = url;
    link.download = fileName;
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
};
