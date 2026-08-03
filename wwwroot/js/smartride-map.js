/**
 * smartride-map.js
 * Shared map utilities for SmartRide.
 * Uses MapLibre GL JS (WebGL vector rendering) for all maps.
 * Provides: createMapLibre, drawAnimatedRoute, keepRouteOnZoom, pin helpers, OSRM utils.
 *
 * Include maplibre-gl.js BEFORE this file.
 * ALSO still exports Leaflet-compatible stubs for legacy code paths.
 */
(function (window) {
  'use strict';

  // ── MapLibre GL map factory ─────────────────────────────────────────────────
  // OpenFreeMap Positron: clean, fast WebGL vector tiles with slightly darker water.
  // Water appears as #a8d4e8 (richer blue) vs land #f5f5f0 — clearly distinct.
  var ML_STYLE = 'https://tiles.openfreemap.org/styles/positron';

  /**
   * createMapLibre(containerId, opts)
   *   opts: { center:[lng,lat], zoom, minZoom, maxZoom }
   * Returns a maplibregl.Map instance.
   */
  function createMapLibre(containerId, opts) {
    opts = opts || {};
    var map = new maplibregl.Map({
      container:          containerId,
      style:              ML_STYLE,
      center:             opts.center  || [78.9629, 20.5937],
      zoom:               opts.zoom    !== undefined ? opts.zoom : 4.5,
      minZoom:            opts.minZoom !== undefined ? opts.minZoom : 2,
      maxZoom:            opts.maxZoom !== undefined ? opts.maxZoom : 19,
      attributionControl: false,
      fadeDuration:       0,
      scrollZoom:         { around: 'center' },
      antialias:          false
    });
    map.scrollZoom.setWheelZoomRate(1 / 250);

    // Add navigation (zoom) control
    map.addControl(new maplibregl.NavigationControl({ showCompass: false }), 'bottom-right');

    // Expose a helper to wait for style load before adding layers
    map._srStyleLoaded = false;
    map._srPendingOps  = [];
    map.on('load', function () {
      map._srStyleLoaded = true;
      // Slightly darken water by overriding the water fill layer paint
      try {
        // Positron water layer is typically 'water' or has type 'fill' + filter for water
        var layers = map.getStyle().layers || [];
        layers.forEach(function(l) {
          if (l.type === 'fill' && l.id && (l.id.indexOf('water') !== -1 || l.id.indexOf('sea') !== -1 || l.id.indexOf('ocean') !== -1)) {
            map.setPaintProperty(l.id, 'fill-color', '#7ab8d4');
          }
        });
        // Also try common positron water paint names
        ['water', 'water_area', 'water_polygon', 'waterway_polygon'].forEach(function(id) {
          try { map.setPaintProperty(id, 'fill-color', '#7ab8d4'); } catch(e) {}
        });
      } catch(e) {}

      // Route source setup
      if (!map.getSource('sr-route')) {
        map.addSource('sr-route', {
          type: 'geojson',
          data: { type: 'Feature', geometry: { type: 'LineString', coordinates: [] } }
        });
        map.addLayer({
          id:     'sr-route',
          type:   'line',
          source: 'sr-route',
          layout: { 'line-cap': 'round', 'line-join': 'round' },
          paint:  { 'line-color': '#000', 'line-width': 5, 'line-opacity': 0 }
        });
      }
      // Also route for driver-approach (dashed blue)
      if (!map.getSource('sr-approach')) {
        map.addSource('sr-approach', {
          type: 'geojson',
          data: { type: 'Feature', geometry: { type: 'LineString', coordinates: [] } }
        });
        map.addLayer({
          id:     'sr-approach',
          type:   'line',
          source: 'sr-approach',
          layout: { 'line-cap': 'round', 'line-join': 'round' },
          paint:  {
            'line-color':    '#276EF1',
            'line-width':    4,
            'line-opacity':  0,
            'line-dasharray': [2, 2]
          }
        });
      }

      map._srPendingOps.forEach(function(fn) { try { fn(); } catch(e) {} });
      map._srPendingOps = [];
    });

    function withStyle(fn) {
      if (map._srStyleLoaded) { try { fn(); } catch(e) {} }
      else map._srPendingOps.push(fn);
    }
    map._srWithStyle = withStyle;

    return map;
  }

  // ── Markers ─────────────────────────────────────────────────────────────────
  function _pinEl(fill) {
    var el = document.createElement('div');
    el.style.cssText = 'cursor:pointer';
    var inner = document.createElement('div');
    inner.className = 'sr-maplibre-pin';
    inner.innerHTML =
      '<svg xmlns="http://www.w3.org/2000/svg" width="27" height="43" viewBox="0 0 27 43">' +
        '<defs><filter id="mlpf" x="-40%" y="-20%" width="180%" height="160%">' +
          '<feDropShadow dx="0" dy="3" stdDeviation="2.5" flood-color="rgba(0,0,0,.3)"/>' +
        '</filter></defs>' +
        '<path d="M13.5 0C6.044 0 0 6.044 0 13.5c0 10.215 13.5 29.5 13.5 29.5S27 23.715 27 13.5' +
          'C27 6.044 20.956 0 13.5 0z" fill="' + fill + '" filter="url(#mlpf)"/>' +
        '<circle cx="13.5" cy="13.5" r="5.5" fill="#fff"/>' +
      '</svg>';
    el.appendChild(inner);
    return el;
  }

  function _carEl(color, rotateDeg) {
    color = color || '#276EF1';
    rotateDeg = rotateDeg || 0;
    var el = document.createElement('div');
    el.innerHTML =
      '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 40 52" width="40" height="52"' +
      ' style="transform:rotate(' + rotateDeg + 'deg);transform-origin:50% 100%;display:block">' +
        '<defs><filter id="mlcar"><feDropShadow dx="0" dy="2" stdDeviation="2" flood-color="rgba(0,0,0,0.4)"/></filter></defs>' +
        '<path d="M20 0C12.27 0 6 6.27 6 14c0 10.5 14 38 14 38s14-27.5 14-38C34 6.27 27.73 0 20 0z"' +
        ' fill="' + color + '" filter="url(#mlcar)"/>' +
        '<circle cx="20" cy="14" r="11" fill="white" opacity="0.95"/>' +
        '<rect x="13" y="11" width="14" height="8" rx="2" fill="' + color + '"/>' +
        '<rect x="15" y="8"  width="10" height="6"  rx="2" fill="' + color + '" opacity="0.8"/>' +
        '<circle cx="16" cy="19" r="2.2" fill="#333"/>' +
        '<circle cx="24" cy="19" r="2.2" fill="#333"/>' +
        '<circle cx="16" cy="19" r="1"   fill="#aaa"/>' +
        '<circle cx="24" cy="19" r="1"   fill="#aaa"/>' +
      '</svg>';
    el.style.cssText = 'cursor:pointer;width:40px;height:52px';
    return el;
  }

  /**
   * addPickupMarker(map, lngLat) → maplibregl.Marker
   */
  function addPickupMarker(map, lngLat) {
    var el = _pinEl('#1a73e8');
    return new maplibregl.Marker({ element: el, anchor: 'bottom' })
      .setLngLat(lngLat).addTo(map);
  }

  function addDestMarker(map, lngLat) {
    var el = _pinEl('#ea4335');
    return new maplibregl.Marker({ element: el, anchor: 'bottom' })
      .setLngLat(lngLat).addTo(map);
  }

  /**
   * addCarMarker(map, lngLat, color, rotateDeg) → maplibregl.Marker
   */
  function addCarMarker(map, lngLat, color, rotateDeg) {
    var el = _carEl(color, rotateDeg);
    return new maplibregl.Marker({ element: el, anchor: 'bottom' })
      .setLngLat(lngLat).addTo(map);
  }

  /** Circle + arrow driver marker (bearing in degrees, 0 = north) */
  function _arrowEl(bearingDeg) {
    bearingDeg = bearingDeg || 0;
    var el = document.createElement('div');
    el.style.cssText = 'width:34px;height:34px;cursor:pointer';
    var inner = document.createElement('div');
    inner.className = 'sr-driver-arrow';
    inner.style.cssText = 'transform:rotate(' + bearingDeg + 'deg);transition:transform .25s ease';
    inner.innerHTML =
      '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 34 34" width="34" height="34">' +
        '<circle cx="17" cy="17" r="15" fill="#000" stroke="#fff" stroke-width="2.5"/>' +
        '<path d="M17 8 L22 22 L17 18 L12 22 Z" fill="#fff"/>' +
      '</svg>';
    el.appendChild(inner);
    el._srSetBearing = function(deg) { inner.style.transform = 'rotate(' + deg + 'deg)'; };
    return el;
  }

  function addDriverArrowMarker(map, lngLat, bearingDeg) {
    var el = _arrowEl(bearingDeg);
    var marker = new maplibregl.Marker({ element: el, anchor: 'center' })
      .setLngLat(lngLat).addTo(map);
    marker.setBearing = function(deg) { el._srSetBearing(deg); };
    return marker;
  }

  /** Pickup pin with optional "You are here" label */
  function addYouAreHereMarker(map, lngLat, label) {
    label = label || 'You are here';
    var wrap = document.createElement('div');
    wrap.style.cssText = 'display:flex;flex-direction:column;align-items:center;pointer-events:none';
    var lb = document.createElement('div');
    lb.textContent = label;
    lb.style.cssText = 'background:#000;color:#fff;font-size:.62rem;font-weight:700;padding:4px 10px;border-radius:50px;white-space:nowrap;margin-bottom:3px;box-shadow:0 2px 8px rgba(0,0,0,.25);letter-spacing:.02em';
    wrap.appendChild(lb);
    wrap.appendChild(_pinEl('#1a73e8'));
    return new maplibregl.Marker({ element: wrap, anchor: 'bottom' })
      .setLngLat(lngLat).addTo(map);
  }

  function trimRouteFromPosition(coords, lng, lat) {
    if (!coords || coords.length < 2) return coords || [];
    var bestIdx = 0, bestDist = Infinity;
    for (var i = 0; i < coords.length; i++) {
      var dx = coords[i][0] - lng, dy = coords[i][1] - lat;
      var d = dx * dx + dy * dy;
      if (d < bestDist) { bestDist = d; bestIdx = i; }
    }
    var trimmed = coords.slice(bestIdx);
    if (trimmed.length < 2 && bestIdx > 0) trimmed = coords.slice(bestIdx - 1);
    return trimmed.length ? trimmed : coords;
  }

  function setRouteCoords(map, sourceId, coords, layerId) {
    sourceId = sourceId || 'sr-route';
    layerId = layerId || sourceId;
    map._srWithStyle(function() {
      try {
        map.getSource(sourceId).setData({
          type: 'Feature',
          geometry: { type: 'LineString', coordinates: coords || [] }
        });
        if (coords && coords.length > 1) {
          map.setPaintProperty(layerId, 'line-opacity', 1);
        }
      } catch(e) {}
    });
  }

  function addPassengerMarker(map, lngLat) {
    var el = document.createElement('div');
    el.style.cssText = 'cursor:pointer;width:40px;height:52px';
    var inner = document.createElement('div');
    inner.className = 'sr-maplibre-pin';
    inner.innerHTML =
      '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 40 52" width="40" height="52">' +
        '<defs><filter id="mlpass"><feDropShadow dx="0" dy="2" stdDeviation="2" flood-color="rgba(0,0,0,0.4)"/></filter></defs>' +
        '<path d="M20 0C12.27 0 6 6.27 6 14c0 10.5 14 38 14 38s14-27.5 14-38C34 6.27 27.73 0 20 0z"' +
        ' fill="#22c55e" filter="url(#mlpass)"/>' +
        '<circle cx="20" cy="13" r="6" fill="white"/>' +
        '<circle cx="20" cy="11" r="3" fill="#22c55e"/>' +
        '<path d="M13 23c0-3.87 3.13-7 7-7s7 3.13 7 7" fill="#22c55e" opacity="0.6"/>' +
      '</svg>';
    el.appendChild(inner);
    return new maplibregl.Marker({ element: el, anchor: 'bottom' })
      .setLngLat(lngLat).addTo(map);
  }

  // ── OSRM route fetch ─────────────────────────────────────────────────────────
  function getOsrmRoute(fromLat, fromLng, toLat, toLng) {
    var url = 'https://router.project-osrm.org/route/v1/driving/' +
      fromLng + ',' + fromLat + ';' + toLng + ',' + toLat +
      '?overview=full&geometries=geojson&steps=false';
    return fetch(url)
      .then(function(r) { return r.json(); })
      .then(function(data) {
        if (data.code !== 'Ok' || !data.routes || !data.routes.length) return null;
        var route = data.routes[0];
        return {
          coords:      route.geometry.coordinates, // [[lng,lat],...]
          distanceKm:  parseFloat((route.distance / 1000).toFixed(2)),
          durationMin: Math.round(route.duration / 60)
        };
      })
      .catch(function() { return null; });
  }

  // ── Animated route draw on MapLibre map ──────────────────────────────────────
  /**
   * drawAnimatedRoute(map, fromLngLat, toLngLat, opts)
   *   fromLngLat / toLngLat: { lat, lng } or [lng, lat] array
   *   opts: { color, weight, sourceId, layerId }
   * Returns Promise<{ coords, distanceKm, durationMin }>
   *
   * The route is drawn as a MapLibre line layer — survives all zoom/pan, no SVG clipping.
   * Width is expressed in pixels at all zoom levels (does NOT scale with geographic zoom).
   */
  function drawAnimatedRoute(map, fromLngLat, toLngLat, opts) {
    opts = opts || {};
    var color    = opts.color    || '#000';
    var weight   = opts.weight   || 5;
    var sourceId = opts.sourceId || 'sr-route';
    var layerId  = opts.layerId  || 'sr-route';

    // Normalise coordinates
    var from = _normCoord(fromLngLat);
    var to   = _normCoord(toLngLat);

    return getOsrmRoute(from.lat, from.lng, to.lat, to.lng)
      .then(function(route) {
        if (!route) return Promise.reject('NO_ROUTE');

        function updateLayer() {
          // Update color/weight on the layer
          try {
            map.setPaintProperty(layerId, 'line-color',  color);
            map.setPaintProperty(layerId, 'line-width',  weight);
            if (opts.dashed) {
              map.setPaintProperty(layerId, 'line-dasharray', [2, 2]);
            } else {
              try { map.setPaintProperty(layerId, 'line-dasharray', undefined); } catch(e) {}
            }
          } catch(e) {}

          var drawCoords = route.coords;
          var useProgress = opts.animate !== false;

          function finishRoute() {
            map.getSource(sourceId).setData({
              type: 'Feature',
              geometry: { type: 'LineString', coordinates: drawCoords }
            });
            try { map.setPaintProperty(layerId, 'line-opacity', 1); } catch(e) {}

            if (opts.fitBounds !== false) {
              var lngs = drawCoords.map(function(c) { return c[0]; });
              var lats  = drawCoords.map(function(c) { return c[1]; });
              map.fitBounds(
                [[Math.min.apply(null,lngs), Math.min.apply(null,lats)],
                 [Math.max.apply(null,lngs), Math.max.apply(null,lats)]],
                { padding: 70, duration: 700 }
              );
            }
          }

          if (!useProgress || drawCoords.length < 2) {
            finishRoute();
            return;
          }

          try { map.setPaintProperty(layerId, 'line-opacity', 1); } catch(e) {}
          map.getSource(sourceId).setData({
            type: 'Feature',
            geometry: { type: 'LineString', coordinates: [drawCoords[0]] }
          });

          var start = null;
          var duration = opts.drawDuration || 1400;
          var total = drawCoords.length;
          function drawFrame(ts) {
            if (!start) start = ts;
            var t = Math.min((ts - start) / duration, 1);
            var count = Math.max(2, Math.floor(t * total));
            map.getSource(sourceId).setData({
              type: 'Feature',
              geometry: { type: 'LineString', coordinates: drawCoords.slice(0, count) }
            });
            if (t < 1) requestAnimationFrame(drawFrame);
            else finishRoute();
          }
          requestAnimationFrame(drawFrame);
        }

        map._srWithStyle(updateLayer);

        return route;
      });
  }

  /**
   * clearRoute(map, sourceId, layerId)
   * Clears a previously drawn route from the map.
   */
  function clearRoute(map, sourceId, layerId) {
    sourceId = sourceId || 'sr-route';
    layerId  = layerId  || 'sr-route';
    map._srWithStyle(function() {
      try {
        map.getSource(sourceId).setData({ type: 'Feature', geometry: { type: 'LineString', coordinates: [] } });
        map.setPaintProperty(layerId, 'line-opacity', 0);
      } catch(e) {}
    });
  }

  // ── keepRouteOnZoom — no-op for MapLibre (WebGL auto-handles zoom) ───────────
  // Kept for API compatibility with old Leaflet-based code.
  function keepRouteOnZoom(map, polylineRef) {
    // MapLibre routes are GeoJSON layers — they automatically re-render at all zooms.
    // The road width stays constant in pixels regardless of zoom (correct behavior).
    // No action needed.
  }

  // ── Utility ──────────────────────────────────────────────────────────────────
  function _normCoord(c) {
    if (!c) return { lat: 0, lng: 0 };
    if (typeof c.lat === 'number') return c;
    if (Array.isArray(c)) return { lat: c[1], lng: c[0] };
    return c;
  }

  function haversineKm(lat1, lng1, lat2, lng2) {
    var R = 6371,
        dLat = (lat2-lat1)*Math.PI/180,
        dLng = (lng2-lng1)*Math.PI/180;
    var a = Math.sin(dLat/2)*Math.sin(dLat/2) +
            Math.cos(lat1*Math.PI/180)*Math.cos(lat2*Math.PI/180)*
            Math.sin(dLng/2)*Math.sin(dLng/2);
    return R*2*Math.atan2(Math.sqrt(a),Math.sqrt(1-a));
  }

  function isOnRoad(lat, lng) {
    return fetch('https://router.project-osrm.org/nearest/v1/driving/'+lng+','+lat+'?number=1')
      .then(function(r) { return r.json(); })
      .then(function(d) {
        if (d.code !== 'Ok' || !d.waypoints || !d.waypoints.length) return false;
        var wp = d.waypoints[0].location;
        return haversineKm(lat, lng, wp[1], wp[0]) < 0.6;
      })
      .catch(function() { return true; });
  }

  // ── Inject shared CSS (pin drop animation + MapLibre polish) ─────────────────
  (function() {
    var s = document.createElement('style');
    s.textContent =
      '@keyframes srPinDrop{' +
        '0%{transform:translateY(-28px) scale(.55);opacity:0}' +
        '65%{transform:translateY(4px) scale(1.1)}' +
        '85%{transform:translateY(-3px) scale(.97)}' +
        '100%{transform:translateY(0) scale(1);opacity:1}' +
      '}' +
      '.sr-maplibre-pin{animation:srPinDrop .38s cubic-bezier(.34,1.2,.64,1) both}' +
      // Suppress MapLibre branding (legal: attribution data still present in style)
      '.maplibregl-ctrl-attrib{display:none!important}' +
      '.maplibregl-ctrl-logo{display:none!important}' +
      // ── Legacy Leaflet compatibility (used in any remaining Leaflet maps) ──
      '.sr-pin-drop{animation:srPinDrop .38s cubic-bezier(.34,1.2,.64,1) both}' +
      '.leaflet-control-attribution{font-size:0!important;opacity:.01!important;pointer-events:none}' +
      '.leaflet-zoom-animated{transition:transform .22s cubic-bezier(.25,.46,.45,.94)!important}' +
      '.leaflet-tile-container{will-change:transform}' +
      '.leaflet-tile{transition:opacity .15s linear!important}' +
      '.leaflet-fade-anim .leaflet-tile-container{opacity:1!important}' +
      '@keyframes srRouteDraw{from{stroke-dashoffset:var(--sr-route-len,3000)}to{stroke-dashoffset:0}}';
    document.head.appendChild(s);
  }());

  // ── Legacy Leaflet stubs (fallback for any view still using Leaflet) ──────────
  // These use the same MapLibre icons for visual consistency.
  function makePickupIcon() {
    return (typeof L !== 'undefined') ? L.divIcon({
      html:       '<div class="sr-pin-drop">' + _legacyPinSvg('#1a73e8') + '</div>',
      iconSize:   [27, 43], iconAnchor: [13, 43], popupAnchor: [0, -43], className: ''
    }) : null;
  }

  function makeDestIcon() {
    return (typeof L !== 'undefined') ? L.divIcon({
      html:       '<div class="sr-pin-drop">' + _legacyPinSvg('#ea4335') + '</div>',
      iconSize:   [27, 43], iconAnchor: [13, 43], popupAnchor: [0, -43], className: ''
    }) : null;
  }

  function makeCarIcon(color, rotateDeg) {
    color = color || '#276EF1'; rotateDeg = rotateDeg || 0;
    if (typeof L === 'undefined') return null;
    var svg =
      '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 40 52" width="40" height="52"' +
      ' style="transform:rotate(' + rotateDeg + 'deg);transform-origin:50% 100%;display:block">' +
        '<defs><filter id="shcar"><feDropShadow dx="0" dy="2" stdDeviation="2" flood-color="rgba(0,0,0,0.4)"/></filter></defs>' +
        '<path d="M20 0C12.27 0 6 6.27 6 14c0 10.5 14 38 14 38s14-27.5 14-38C34 6.27 27.73 0 20 0z"' +
        ' fill="' + color + '" filter="url(#shcar)"/>' +
        '<circle cx="20" cy="14" r="11" fill="white" opacity="0.95"/>' +
        '<rect x="13" y="11" width="14" height="8" rx="2" fill="' + color + '"/>' +
        '<rect x="15" y="8"  width="10" height="6"  rx="2" fill="' + color + '" opacity="0.8"/>' +
        '<circle cx="16" cy="19" r="2.2" fill="#333"/>' +
        '<circle cx="24" cy="19" r="2.2" fill="#333"/>' +
        '<circle cx="16" cy="19" r="1"   fill="#aaa"/>' +
        '<circle cx="24" cy="19" r="1"   fill="#aaa"/>' +
      '</svg>';
    return L.divIcon({ html: svg, iconSize: [40,52], iconAnchor: [20,52], popupAnchor: [0,-52], className: '' });
  }

  function _legacyPinSvg(fill) {
    return '<svg xmlns="http://www.w3.org/2000/svg" width="27" height="43" viewBox="0 0 27 43">' +
      '<defs><filter id="smpin" x="-40%" y="-20%" width="180%" height="160%">' +
        '<feDropShadow dx="0" dy="3" stdDeviation="2.5" flood-color="rgba(0,0,0,0.30)"/>' +
      '</filter></defs>' +
      '<path d="M13.5 0C6.044 0 0 6.044 0 13.5c0 10.215 13.5 29.5 13.5 29.5S27 23.715 27 13.5' +
        'C27 6.044 20.956 0 13.5 0z" fill="' + fill + '" filter="url(#smpin)"/>' +
      '<circle cx="13.5" cy="13.5" r="5.5" fill="#fff"/>' +
      '</svg>';
  }

  // Legacy createMap (Leaflet) — kept for backward compat
  function createMap(elId, opts) {
    if (typeof L === 'undefined') return null;
    var defaults = {
      zoomControl: false, attributionControl: true,
      zoomAnimation: true, zoomAnimationThreshold: 4,
      fadeAnimation: true, markerZoomAnimation: true,
      wheelPxPerZoomLevel: 60, wheelDebounceTime: 40
    };
    return L.map(elId, Object.assign({}, defaults, opts || {}));
  }

  // Legacy initTiles (Leaflet)
  function initTiles(map) {
    if (typeof L === 'undefined') return;
    L.tileLayer('https://{s}.basemaps.cartocdn.com/rastertiles/voyager/{z}/{x}/{y}{r}.png', {
      attribution: '© OpenStreetMap © CARTO',
      subdomains: 'abcd', maxZoom: 19, keepBuffer: 6,
      updateWhenZooming: false, crossOrigin: true
    }).addTo(map);
  }

  // ── Shared-ride multi-stop + segment layers ─────────────────────────────────

  function ensureSharedLayers(map) {
    function add() {
      if (!map.getSource('sr-shared')) {
        map.addSource('sr-shared', {
          type: 'geojson',
          data: { type: 'Feature', geometry: { type: 'LineString', coordinates: [] } }
        });
        map.addLayer({
          id: 'sr-shared', type: 'line', source: 'sr-shared',
          layout: { 'line-cap': 'round', 'line-join': 'round' },
          paint: { 'line-color': '#16a34a', 'line-width': 6, 'line-opacity': 0.9 }
        });
      }
      if (!map.getSource('sr-private')) {
        map.addSource('sr-private', {
          type: 'geojson',
          data: { type: 'Feature', geometry: { type: 'LineString', coordinates: [] } }
        });
        map.addLayer({
          id: 'sr-private', type: 'line', source: 'sr-private',
          layout: { 'line-cap': 'round', 'line-join': 'round' },
          paint: {
            'line-color': '#64748b', 'line-width': 4, 'line-opacity': 0.75,
            'line-dasharray': [1.5, 1.5]
          }
        });
      }
    }
    if (map._srStyleLoaded) add();
    else map._srPendingOps.push(add);
  }

  /** Multi-waypoint OSRM: stops = [{lat,lng}, ...] in order */
  function getOsrmMultiStopRoute(stops) {
    if (!stops || stops.length < 2) return Promise.resolve(null);
    var coords = stops.map(function (s) {
      return s.lng + ',' + s.lat;
    }).join(';');
    var url = 'https://router.project-osrm.org/route/v1/driving/' + coords +
      '?overview=full&geometries=geojson&steps=false';
    return fetch(url)
      .then(function (r) { return r.json(); })
      .then(function (data) {
        if (data.code !== 'Ok' || !data.routes || !data.routes.length) return null;
        var route = data.routes[0];
        return {
          coords: route.geometry.coordinates,
          distanceKm: parseFloat((route.distance / 1000).toFixed(2)),
          durationMin: Math.round(route.duration / 60),
          legs: (route.legs || []).map(function (l) {
            return {
              distanceKm: parseFloat((l.distance / 1000).toFixed(2)),
              durationMin: Math.round(l.duration / 60)
            };
          })
        };
      })
      .catch(function () { return null; });
  }

  /**
   * Draw full multi-stop route; optionally split shared vs private halves.
   * stops: [{lat,lng,stopType,label}]
   */
  function drawMultiStopRoute(map, stops, opts) {
    opts = opts || {};
    ensureSharedLayers(map);
    return getOsrmMultiStopRoute(stops).then(function (route) {
      if (!route) {
        // Fallback: straight lines between stops
        var line = stops.map(function (s) { return [s.lng, s.lat]; });
        route = { coords: line, distanceKm: 0, durationMin: 0, legs: [] };
      }

      function apply() {
        try {
          map.getSource('sr-route').setData({
            type: 'Feature',
            geometry: { type: 'LineString', coordinates: route.coords }
          });
          map.setPaintProperty('sr-route', 'line-opacity', 0.35);
          map.setPaintProperty('sr-route', 'line-color', '#0f172a');
        } catch (e) {}

        // Highlight: first half ≈ approach/private, mid section ≈ shared
        var mid = Math.floor(route.coords.length / 2);
        var q1 = Math.floor(route.coords.length / 4);
        var q3 = Math.floor(route.coords.length * 3 / 4);
        try {
          map.getSource('sr-private').setData({
            type: 'Feature',
            geometry: { type: 'LineString', coordinates: route.coords.slice(0, q1 + 1).concat(route.coords.slice(q3)) }
          });
          map.getSource('sr-shared').setData({
            type: 'Feature',
            geometry: { type: 'LineString', coordinates: route.coords.slice(q1, q3 + 1) }
          });
        } catch (e) {}

        if (opts.fitBounds !== false && route.coords.length) {
          var lngs = route.coords.map(function (c) { return c[0]; });
          var lats = route.coords.map(function (c) { return c[1]; });
          map.fitBounds(
            [[Math.min.apply(null, lngs), Math.min.apply(null, lats)],
             [Math.max.apply(null, lngs), Math.max.apply(null, lats)]],
            { padding: 60, maxZoom: 14 }
          );
        }
      }

      if (map._srStyleLoaded) apply();
      else map._srPendingOps.push(apply);

      return route;
    });
  }

  // ── Anonymous stop marker tracking ───────────────────────────────────────────
  var _anonymousStopMarkers = {}; // tripId -> marker

  /** Anonymous co-rider stop pin (no identity) - now with tracking */
  function addAnonymousStopMarker(map, lngLat, label, kind, tripId) {
    var el = document.createElement('div');
    el.style.cssText = 'display:flex;flex-direction:column;align-items:center;cursor:default';
    var color = kind === 'Drop' ? '#ef4444' : '#3b82f6';
    el.innerHTML =
      '<div style="background:' + color + ';color:#fff;font:600 11px/1 system-ui,sans-serif;' +
      'padding:4px 8px;border-radius:999px;box-shadow:0 2px 8px rgba(0,0,0,.25);white-space:nowrap">' +
      (label || 'Stop') + '</div>' +
      '<div style="width:0;height:0;border-left:6px solid transparent;border-right:6px solid transparent;' +
      'border-top:8px solid ' + color + '"></div>';
    var marker = new maplibregl.Marker({ element: el, anchor: 'bottom' })
      .setLngLat(lngLat).addTo(map);
    // Track marker by tripId if provided
    if (tripId) {
      _anonymousStopMarkers[tripId] = marker;
    }
    return marker;
  }

  /** Yellow pin for P2 pickup location during mid-ride shared ride matching */
  function addYellowPinMarker(map, lngLat, label, tripId) {
    var el = document.createElement('div');
    el.style.cssText = 'display:flex;flex-direction:column;align-items:center;cursor:default';
    el.innerHTML =
      '<div style="background:#fbbf24;color:#000;font:600 11px/1 system-ui,sans-serif;' +
      'padding:4px 8px;border-radius:999px;box-shadow:0 2px 8px rgba(0,0,0,.25);white-space:nowrap">' +
      (label || 'P2 Pickup') + '</div>' +
      '<div style="width:0;height:0;border-left:6px solid transparent;border-right:6px solid transparent;' +
      'border-top:8px solid #fbbf24"></div>';
    var marker = new maplibregl.Marker({ element: el, anchor: 'bottom' })
      .setLngLat(lngLat).addTo(map);
    // Track marker by tripId if provided
    if (tripId) {
      _anonymousStopMarkers[tripId] = marker;
    }
    return marker;
  }

  /** Remove a previously-added anonymous stop marker by tripId */
  function removeAnonymousStopMarker(tripId) {
    var marker = _anonymousStopMarkers[tripId];
    if (marker) {
      marker.remove();
      delete _anonymousStopMarkers[tripId];
    }
  }

  // ── Public API ──────────────────────────────────────────────────────────────
  window.SmartRideMap = {
    // MapLibre (primary)
    createMapLibre:     createMapLibre,
    addPickupMarker:    addPickupMarker,
    addDestMarker:      addDestMarker,
    addCarMarker:       addCarMarker,
    addDriverArrowMarker: addDriverArrowMarker,
    addYouAreHereMarker:  addYouAreHereMarker,
    addPassengerMarker: addPassengerMarker,
    addAnonymousStopMarker: addAnonymousStopMarker,
    addYellowPinMarker: addYellowPinMarker,
    removeAnonymousStopMarker: removeAnonymousStopMarker,
    drawAnimatedRoute:  drawAnimatedRoute,
    drawMultiStopRoute: drawMultiStopRoute,
    ensureSharedLayers: ensureSharedLayers,
    clearRoute:         clearRoute,
    setRouteCoords:     setRouteCoords,
    trimRouteFromPosition: trimRouteFromPosition,
    getOsrmRoute:       getOsrmRoute,
    getOsrmMultiStopRoute: getOsrmMultiStopRoute,
    // Zoom helper (no-op for MapLibre, kept for API compat)
    keepRouteOnZoom:    keepRouteOnZoom,
    // Utilities
    haversineKm:        haversineKm,
    isOnRoad:           isOnRoad,
    // Legacy Leaflet stubs (backward compat)
    createMap:          createMap,
    initTiles:          initTiles,
    makePickupIcon:     makePickupIcon,
    makeDestIcon:       makeDestIcon,
    makeCarIcon:        makeCarIcon,
    buildQrImageUrl:    buildQrImageUrl,
    buildUpiPayUrl:     buildUpiPayUrl,
    isValidUpiId:       isValidUpiId
  };

  /** UPI deep-link — passenger pays driver (upi://pay, not collect) */
  function buildUpiPayUrl(pa, pn, amount, note) {
    if (!pa) return '';
    var url = 'upi://pay?pa=' + encodeURIComponent(pa) +
              '&pn=' + encodeURIComponent(pn || 'Driver') +
              '&cu=INR';
    if (amount > 0) url += '&am=' + Number(amount).toFixed(2);
    if (note) url += '&tn=' + encodeURIComponent(note);
    return url;
  }

  function isValidUpiId(id) {
    if (!id || typeof id !== 'string') return false;
    return /^[a-zA-Z0-9._-]{2,256}@[a-zA-Z]{2,64}$/.test(id.trim());
  }

  /** QR image URL — Google Charts QR API is deprecated; use qrserver.com */
  function buildQrImageUrl(data, size) {
    var s = size || 220;
    return 'https://api.qrserver.com/v1/create-qr-code/?size=' + s + 'x' + s + '&data=' + encodeURIComponent(data || '');
  }

}(window));
