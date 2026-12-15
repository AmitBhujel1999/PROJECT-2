package com.ameet.accounting;

import android.Manifest;
import android.app.Activity;
import android.app.DownloadManager;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.graphics.Color;
import android.graphics.Insets;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Environment;
import android.text.InputType;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowInsets;
import android.view.inputmethod.EditorInfo;
import android.webkit.CookieManager;
import android.webkit.JavascriptInterface;
import android.webkit.URLUtil;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebResourceResponse;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.Button;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;
import android.window.OnBackInvokedDispatcher;

/**
 * Thin Android wrapper around the accounting web app.
 *
 * Three ways to open the books:
 *  - the computer on the shop Wi-Fi (its address): live, all data stays on the computer;
 *  - the online copy (Firebase website), away from the shop;
 *  - the tablet copy: the screens are built into this app (assets/web) and served from
 *    https://appassets.androidplatform.net, so they open with no internet at all. The copy of the
 *    books and the entries made on the tablet are kept in the app; whenever the computer can be
 *    reached, the screens sync with it through {@link Bridge#post} (calls made here in Java, so the
 *    browser's network rules for web pages do not get in the way).
 */
public class MainActivity extends Activity {

    private static final String PREFS = "accounting";
    private static final String KEY_SERVER = "server";
    private static final String DEFAULT_SERVER = "http://192.168.1.84:4173";
    /** Online copy of the books (Firebase), for phones away from the shop Wi-Fi. */
    private static final String CLOUD = "https://mero-lekhapal.web.app";
    /** Tablet copy: the screens built into the app (assets/web). */
    private static final String APP = "https://appassets.androidplatform.net";
    private static final String APP_HOST = "appassets.androidplatform.net";
    private static final String KEY_MODE = "mode";
    private static final int NAVY = Color.rgb(0x17, 0x1c, 0x2b);
    private static final int BLUE = Color.rgb(0x26, 0x59, 0xa6);

    private FrameLayout root;
    private WebView web;
    private String server;
    private String pendingDownload;
    /** Showing the online copy instead of the computer. */
    private boolean online;
    /** Showing the tablet copy (works without internet). */
    private boolean tablet;

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        root = new FrameLayout(this);
        root.setBackgroundColor(NAVY);
        // Android 15+ draws apps edge to edge: keep content clear of the status
        // bar, navigation bar and on-screen keyboard.
        root.setOnApplyWindowInsetsListener((v, insets) -> {
            if (Build.VERSION.SDK_INT >= 30) {
                Insets i = insets.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.ime());
                v.setPadding(i.left, i.top, i.right, i.bottom);
            } else {
                v.setPadding(insets.getSystemWindowInsetLeft(), insets.getSystemWindowInsetTop(),
                        insets.getSystemWindowInsetRight(), insets.getSystemWindowInsetBottom());
            }
            return insets;
        });
        setContentView(root);
        setupBack();

        server = prefs().getString(KEY_SERVER, null);
        if (server != null && !validServer(server)) server = null;
        tablet = "tablet".equals(prefs().getString(KEY_MODE, ""));
        if (tablet) showWeb(state);
        else if (server == null) showSetup(null);
        else showWeb(state);
    }

    private SharedPreferences prefs() {
        return getSharedPreferences(PREFS, MODE_PRIVATE);
    }

    // ------------------------------------------------------------------ web view

    /** The built-in screens are in this app (assets/web/_app). */
    private boolean hasScreens() {
        try {
            String[] files = getAssets().list("web/_app");
            return files != null && files.length > 0;
        } catch (java.io.IOException e) {
            return false;
        }
    }

    private void showWeb(Bundle state) {
        if (tablet && !hasScreens()) {
            tablet = false;
            prefs().edit().putString(KEY_MODE, "pc").apply();
            showSetup("This copy of the app does not have the built-in screens. Install the newest MeroLekhapal.apk.");
            return;
        }
        root.removeAllViews();
        web = new WebView(this);
        WebSettings s = web.getSettings();
        s.setJavaScriptEnabled(true);
        s.setDomStorageEnabled(true);
        s.setTextZoom(100);
        s.setSupportZoom(false);
        s.setBuiltInZoomControls(false);
        s.setSupportMultipleWindows(false);
        s.setUserAgentString(s.getUserAgentString() + " AccountingApp/" + BuildConfigVersion());
        CookieManager.getInstance().setAcceptCookie(true);
        CookieManager.getInstance().setAcceptThirdPartyCookies(web, true);
        web.addJavascriptInterface(new Bridge(), "AccountingApp");
        web.setWebViewClient(new Client());
        web.setDownloadListener((url, ua, disposition, mime, length) ->
                download(url, URLUtil.guessFileName(url, disposition, mime)));
        root.addView(web, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        if (state == null || web.restoreState(state) == null)
            web.loadUrl(tablet ? APP + "/dashboard" : online ? CLOUD + "/link" : server + "/dashboard");
        // The tablet copy is inside the app: nothing to wait for.
        if (tablet) return;
        // If the server never answers (wrong address, PC switched off), go back
        // to the address screen instead of leaving a blank page.
        WebView loading = web;
        root.postDelayed(() -> {
            if (web == loading && web.getProgress() < 100 && (web.getUrl() == null || web.getTitle() == null || web.getTitle().isEmpty())) {
                showSetup(online ? "No answer from the online copy. Check the internet connection."
                        : "No answer from " + server + ". Is the computer on and the app started?");
            }
        }, 20000);
    }

    private String BuildConfigVersion() {
        try {
            return getPackageManager().getPackageInfo(getPackageName(), 0).versionName;
        } catch (PackageManager.NameNotFoundException e) {
            return "1";
        }
    }

    @Override
    protected void onSaveInstanceState(Bundle out) {
        super.onSaveInstanceState(out);
        if (web != null) web.saveState(out);
    }

    @Override
    protected void onPause() {
        super.onPause();
        CookieManager.getInstance().flush();
    }

    private class Client extends WebViewClient {
        /** The tablet copy's files, from assets/web; any other path is the app page (it routes itself). */
        @Override
        public WebResourceResponse shouldInterceptRequest(WebView view, WebResourceRequest request) {
            Uri url = request.getUrl();
            if (!APP_HOST.equals(url.getHost())) return null;
            String path = url.getPath() == null || url.getPath().equals("/") ? "/200.html" : url.getPath();
            java.io.InputStream in;
            try {
                in = getAssets().open("web" + path);
            } catch (java.io.IOException e) {
                path = "/200.html";
                try {
                    in = getAssets().open("web/200.html");
                } catch (java.io.IOException e2) {
                    return new WebResourceResponse("text/plain", "utf-8", 404, "Not found", null, null);
                }
            }
            WebResourceResponse r = new WebResourceResponse(mime(path), mime(path).startsWith("text/") ? "utf-8" : null, in);
            java.util.Map<String, String> headers = new java.util.HashMap<>();
            headers.put("Cache-Control", path.startsWith("/_app/immutable/") ? "max-age=31536000" : "no-cache");
            r.setResponseHeaders(headers);
            return r;
        }

        private String mime(String path) {
            String p = path.toLowerCase(java.util.Locale.ROOT);
            if (p.endsWith(".html")) return "text/html";
            if (p.endsWith(".js") || p.endsWith(".mjs")) return "text/javascript";
            if (p.endsWith(".css")) return "text/css";
            if (p.endsWith(".json")) return "application/json";
            if (p.endsWith(".webmanifest")) return "application/manifest+json";
            if (p.endsWith(".svg")) return "image/svg+xml";
            if (p.endsWith(".png")) return "image/png";
            if (p.endsWith(".ico")) return "image/x-icon";
            if (p.endsWith(".woff2")) return "font/woff2";
            if (p.endsWith(".woff")) return "font/woff";
            return "application/octet-stream";
        }

        @Override
        public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
            Uri url = request.getUrl();
            if (APP_HOST.equals(url.getHost())) return false;
            Uri base = Uri.parse(server == null ? "http://localhost" : server);
            String path = url.getPath() == null ? "" : url.getPath();
            boolean same = url.getHost() != null && url.getHost().equals(base.getHost()) && url.getPort() == base.getPort();
            boolean cloud = url.getHost() != null && url.getHost().equals(Uri.parse(CLOUD).getHost());
            if (cloud) {
                // Linking this phone, or the online copy: stays in the app (PDFs need the computer there).
                online = true;
                return false;
            }
            if (!same) {
                // Links to other sites open in the phone's browser.
                try {
                    startActivity(new Intent(Intent.ACTION_VIEW, url));
                } catch (Exception ignored) {
                }
                return true;
            }
            // WebView cannot show PDFs or save exports itself: hand them to Downloads.
            if (path.contains("/pdf/") || url.getQueryParameter("export") != null) {
                download(url.toString(), fileName(url));
                return true;
            }
            return false;
        }

        @Override
        public void onReceivedError(WebView view, WebResourceRequest request, WebResourceError error) {
            if (request.isForMainFrame() && !tablet) showSetup("Could not reach " + (online ? "the online copy" : server) + "\n(" + error.getDescription() + ")");
        }
    }

    /** Called from the web app's More page ("Change server address"). */
    private class Bridge {
        @JavascriptInterface
        public void changeServer() {
            runOnUiThread(() -> showSetup(null));
        }

        @JavascriptInterface
        public String server() {
            return server;
        }

        /**
         * Tablet copy: POST {@code body} (JSON) to the computer and hand the answer to
         * window.__lanReply(id, status, text) — status 0 when the computer could not be reached.
         */
        @JavascriptInterface
        public void post(String id, String url, String body, String token) {
            if (url == null || !(url.startsWith("http://") || url.startsWith("https://")) || !url.contains("/api/offline/")) {
                reply(id, 0, "");
                return;
            }
            new Thread(() -> {
                int status = 0;
                String text = "";
                java.net.HttpURLConnection c = null;
                try {
                    c = (java.net.HttpURLConnection) new java.net.URL(url).openConnection();
                    c.setRequestMethod("POST");
                    c.setConnectTimeout(8000);
                    c.setReadTimeout(120000);
                    c.setDoOutput(true);
                    c.setRequestProperty("Content-Type", "application/json");
                    if (token != null && !token.isEmpty()) c.setRequestProperty("Authorization", "Bearer " + token);
                    byte[] out = body.getBytes(java.nio.charset.StandardCharsets.UTF_8);
                    c.setFixedLengthStreamingMode(out.length);
                    try (java.io.OutputStream os = c.getOutputStream()) {
                        os.write(out);
                    }
                    status = c.getResponseCode();
                    java.io.InputStream in = status >= 400 ? c.getErrorStream() : c.getInputStream();
                    if (in != null) {
                        java.io.ByteArrayOutputStream buf = new java.io.ByteArrayOutputStream();
                        byte[] chunk = new byte[16384];
                        for (int n; (n = in.read(chunk)) > 0; ) buf.write(chunk, 0, n);
                        in.close();
                        text = buf.toString("UTF-8");
                    }
                } catch (Exception e) {
                    status = 0;
                    text = "";
                } finally {
                    if (c != null) c.disconnect();
                }
                reply(id, status, text);
            }).start();
        }

        private void reply(String id, int status, String text) {
            String js = "window.__lanReply && window.__lanReply(" + org.json.JSONObject.quote(id) + "," + status + ","
                    + org.json.JSONObject.quote(text) + ")";
            runOnUiThread(() -> {
                if (web != null) web.evaluateJavascript(js, null);
            });
        }
    }

    // ----------------------------------------------------------------- downloads

    private String fileName(Uri url) {
        String export = url.getQueryParameter("export");
        String[] parts = (url.getPath() == null ? "" : url.getPath()).split("/");
        StringBuilder name = new StringBuilder();
        for (String p : parts) {
            if (p.isEmpty() || p.equals("api") || p.equals("pdf")) continue;
            if (name.length() > 0) name.append('-');
            name.append(p);
        }
        if (name.length() == 0) name.append("document");
        return name + "." + (export != null ? export : "pdf");
    }

    private void download(String url, String name) {
        if (Build.VERSION.SDK_INT < 29
                && checkSelfPermission(Manifest.permission.WRITE_EXTERNAL_STORAGE) != PackageManager.PERMISSION_GRANTED) {
            pendingDownload = url + "\n" + name;
            requestPermissions(new String[]{Manifest.permission.WRITE_EXTERNAL_STORAGE}, 1);
            return;
        }
        try {
            DownloadManager.Request r = new DownloadManager.Request(Uri.parse(url));
            String cookies = CookieManager.getInstance().getCookie(url);
            if (cookies != null) r.addRequestHeader("Cookie", cookies);
            r.addRequestHeader("User-Agent", web.getSettings().getUserAgentString());
            r.setTitle(name);
            r.setNotificationVisibility(DownloadManager.Request.VISIBILITY_VISIBLE_NOTIFY_COMPLETED);
            r.setDestinationInExternalPublicDir(Environment.DIRECTORY_DOWNLOADS, name);
            ((DownloadManager) getSystemService(Context.DOWNLOAD_SERVICE)).enqueue(r);
            Toast.makeText(this, "Downloading " + name + "…", Toast.LENGTH_SHORT).show();
        } catch (Exception e) {
            Toast.makeText(this, "Download failed: " + e.getMessage(), Toast.LENGTH_LONG).show();
        }
    }

    @Override
    public void onRequestPermissionsResult(int code, String[] permissions, int[] results) {
        if (pendingDownload != null && results.length > 0 && results[0] == PackageManager.PERMISSION_GRANTED) {
            String[] p = pendingDownload.split("\n", 2);
            pendingDownload = null;
            download(p[0], p[1]);
        }
    }

    // --------------------------------------------------------------- setup page

    /** Ask for the server address (first launch, connection error, or on request). */
    private void showSetup(String error) {
        root.removeAllViews();
        if (web != null) {
            web.destroy();
            web = null;
        }
        LinearLayout box = new LinearLayout(this);
        box.setOrientation(LinearLayout.VERTICAL);
        box.setGravity(Gravity.CENTER_HORIZONTAL);
        int pad = dp(24);
        box.setPadding(pad, dp(48), pad, pad);

        ImageView logo = new ImageView(this);
        logo.setImageResource(R.drawable.logo);
        logo.setContentDescription("Mero Lekhapal");
        box.addView(logo, new LinearLayout.LayoutParams(dp(56), dp(56)));

        box.addView(text("Mero Lekhapal", 22, Color.WHITE, true), wrap(dp(14)));
        box.addView(text("Accounting & Inventory", 13, Color.argb(140, 255, 255, 255), false), wrap(dp(2)));
        box.addView(text("Connect to your accounting server", 14, Color.argb(170, 255, 255, 255), false), wrap(dp(4)));

        LinearLayout card = new LinearLayout(this);
        card.setOrientation(LinearLayout.VERTICAL);
        card.setPadding(dp(18), dp(18), dp(18), dp(18));
        card.setBackground(rounded(Color.WHITE, 16));

        if (error != null) {
            TextView err = text(error, 13, Color.rgb(0xc0, 0x39, 0x2b), false);
            card.addView(err, wrap(0));
        }
        card.addView(text("Server address", 13, Color.rgb(0x5b, 0x62, 0x75), true), wrap(error != null ? dp(12) : 0));
        EditText input = new EditText(this);
        input.setSingleLine(true);
        input.setInputType(InputType.TYPE_TEXT_VARIATION_URI);
        input.setImeOptions(EditorInfo.IME_ACTION_GO);
        input.setText(server != null ? server : DEFAULT_SERVER);
        input.setSelectAllOnFocus(true);
        card.addView(input, wrap(dp(4)));
        card.addView(text("The address shown when you start the app on your computer, e.g. "
                + DEFAULT_SERVER + ". The phone must be on the same Wi-Fi (or Tailscale).", 12,
                Color.rgb(0x5b, 0x62, 0x75), false), wrap(dp(6)));

        Button connect = new Button(this);
        connect.setText(server != null && error != null ? "Retry" : "Connect");
        connect.setTextColor(Color.WHITE);
        connect.setAllCaps(false);
        connect.setBackground(rounded(BLUE, 10));
        card.addView(connect, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(48)) {{
            topMargin = dp(16);
        }});

        Runnable go = () -> {
            String value = input.getText().toString().trim().replaceAll("/+$", "");
            if (!value.startsWith("http://") && !value.startsWith("https://")) value = "http://" + value;
            if (!validServer(value)) {
                input.setError("Enter an address like " + DEFAULT_SERVER);
                return;
            }
            server = value;
            online = false;
            tablet = false;
            prefs().edit().putString(KEY_SERVER, server).putString(KEY_MODE, "pc").apply();
            showWeb(null);
        };
        connect.setOnClickListener(v -> go.run());
        input.setOnEditorActionListener((v, action, event) -> {
            go.run();
            return true;
        });

        box.addView(card, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT) {{
            topMargin = dp(24);
        }});

        // Away from the shop: the online copy (the phone must have been linked once on the shop Wi-Fi).
        Button cloud = new Button(this);
        cloud.setText("Open online copy (away from the shop)");
        cloud.setTextColor(Color.WHITE);
        cloud.setAllCaps(false);
        cloud.setBackground(rounded(Color.argb(40, 255, 255, 255), 10));
        cloud.setOnClickListener(v -> {
            online = true;
            tablet = false;
            prefs().edit().putString(KEY_MODE, "online").apply();
            showWeb(null);
        });
        box.addView(cloud, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(48)) {{
            topMargin = dp(16);
        }});
        box.addView(text("Shows the last copy uploaded by the computer, from any Wi-Fi or mobile data. "
                + "Link this phone first: on the shop Wi-Fi open More, then Use this phone anywhere.", 12,
                Color.argb(150, 255, 255, 255), false), wrap(dp(8)));
        // Tablet copy: works with no internet; syncs with the computer when it can reach it.
        Button offline = new Button(this);
        offline.setText("Use offline on this tablet (no internet needed)");
        offline.setTextColor(Color.WHITE);
        offline.setAllCaps(false);
        offline.setBackground(rounded(Color.argb(40, 255, 255, 255), 10));
        offline.setOnClickListener(v -> {
            tablet = true;
            online = false;
            prefs().edit().putString(KEY_MODE, "tablet").apply();
            showWeb(null);
        });
        box.addView(offline, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(48)) {{
            topMargin = dp(16);
        }});
        box.addView(text("Keeps the books on this tablet and saves new entries here, even with no Wi-Fi or data. "
                + "Link it once with the computer; it sends its entries and gets new data whenever it reaches the computer "
                + "(shop Wi-Fi or Tailscale).", 12, Color.argb(150, 255, 255, 255), false), wrap(dp(8)));
        android.widget.ScrollView scroll = new android.widget.ScrollView(this);
        scroll.addView(box);
        root.addView(scroll);
    }

    /** http(s)://host[:port] with nothing after it. */
    private static boolean validServer(String value) {
        try {
            java.net.URL u = new java.net.URL(value);
            String path = u.getPath();
            return !u.getHost().isEmpty() && u.getHost().matches("[A-Za-z0-9.-]+")
                    && (path.isEmpty() || path.equals("/")) && u.getQuery() == null;
        } catch (java.net.MalformedURLException e) {
            return false;
        }
    }

    private TextView text(String value, int sp, int color, boolean bold) {
        TextView t = new TextView(this);
        t.setText(value);
        t.setTextSize(TypedValue.COMPLEX_UNIT_SP, sp);
        t.setTextColor(color);
        if (bold) t.setTypeface(Typeface.DEFAULT_BOLD);
        return t;
    }

    private LinearLayout.LayoutParams wrap(int top) {
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        p.topMargin = top;
        return p;
    }

    private GradientDrawable rounded(int color, int radiusDp) {
        GradientDrawable d = new GradientDrawable();
        d.setColor(color);
        d.setCornerRadius(dp(radiusDp));
        return d;
    }

    private int dp(int v) {
        return Math.round(v * getResources().getDisplayMetrics().density);
    }

    // ---------------------------------------------------------------- back key

    private void goBack() {
        if (web != null && web.canGoBack()) web.goBack();
        else if (web == null && (server != null || tablet)) showWeb(null);
        else finish();
    }

    private void setupBack() {
        if (Build.VERSION.SDK_INT >= 33) {
            getOnBackInvokedDispatcher().registerOnBackInvokedCallback(OnBackInvokedDispatcher.PRIORITY_DEFAULT, this::goBack);
        }
    }

    @Override
    @SuppressWarnings("deprecation")
    public void onBackPressed() {
        goBack();
    }
}
