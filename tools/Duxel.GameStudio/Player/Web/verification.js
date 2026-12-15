if (new URLSearchParams(location.search).has("inspect"))
        window.duxel.observe = () => JSON.parse(entry.Observe());
