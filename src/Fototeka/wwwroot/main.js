'use strict';

// ---------------------------------------------------------------- start (after every other script is loaded)
// version next to the name in the header ("1.0.1")
api('/api/version').then((v) => { $('#brandVer').textContent = v.version; }).catch(() => {});
poll();
devFetch(false).then(devStartPolling);
