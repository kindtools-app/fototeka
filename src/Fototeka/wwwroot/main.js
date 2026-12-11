'use strict';

// ---------------------------------------------------------------- start (after every other script is loaded)
poll();
devFetch(false).then(devStartPolling);
