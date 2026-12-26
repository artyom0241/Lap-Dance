package io.github.artyom0241.lapdance;

import android.util.Xml;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;
import org.xmlpull.v1.XmlPullParser;
import org.xmlpull.v1.XmlPullParserException;

import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.io.IOException;
import java.net.HttpURLConnection;
import java.net.URL;
import java.net.URLEncoder;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;
import java.util.regex.Pattern;

final class ReleaseCheck implements Comparable<ReleaseCheck> {
    private static final String REPO="https://github.com/artyom0241/Lap-Dance";
    private static final String API="https://api.github.com/repos/artyom0241/Lap-Dance/releases?per_page=30";
    private static final String TAG_PATH=REPO+"/releases/tag/";
    private static final String PREFIX="android-v";
    private static final Pattern VERSION=Pattern.compile("[0-9]+\\.[0-9]+\\.[0-9]+");
    final String version,url;
    private final int[] parts;

    private ReleaseCheck(String version) {
        this.version=version;
        String[] fields=version.split("\\.");
        parts=new int[]{Integer.parseInt(fields[0]),Integer.parseInt(fields[1]),Integer.parseInt(fields[2])};
        url=REPO+"/releases/download/"+PREFIX+version+"/"+filename();
    }

    private String filename() { return "LapDance-Android-"+version+".apk"; }

    @Override public int compareTo(ReleaseCheck other) {
        for (int i=0;i<parts.length;i++) {
            if (parts[i]!=other.parts[i]) return Integer.compare(parts[i],other.parts[i]);
        }
        return 0;
    }

    private static ReleaseCheck candidate(String tag,ReleaseCheck current) {
        if (!tag.startsWith(PREFIX)) return null;
        String version=tag.substring(PREFIX.length());
        if (!VERSION.matcher(version).matches()) return null;
        try {
            ReleaseCheck release=new ReleaseCheck(version);
            return release.compareTo(current)>0 ? release : null;
        } catch (NumberFormatException invalid) { return null; }
    }

    static ReleaseCheck fromJson(String json,String installed) throws JSONException {
        ReleaseCheck current=new ReleaseCheck(installed),best=null;
        JSONArray releases=new JSONArray(json);
        for (int i=0;i<releases.length();i++) {
            JSONObject entry=releases.optJSONObject(i);
            if (entry==null || entry.optBoolean("draft") || entry.optBoolean("prerelease")) continue;
            ReleaseCheck item=candidate(entry.optString("tag_name"),current);
            JSONArray assets=entry.optJSONArray("assets");
            if (item==null || assets==null || (best!=null && item.compareTo(best)<=0)) continue;
            for (int j=0;j<assets.length();j++) {
                JSONObject asset=assets.optJSONObject(j);
                if (asset!=null && item.filename().equals(asset.optString("name")) && "uploaded".equals(asset.optString("state"))) {
                    best=item;
                    break;
                }
            }
        }
        return best;
    }

    private static final class FeedPage {
        final List<ReleaseCheck> candidates=new ArrayList<>();
        String lastTag;
    }

    private static FeedPage fromFeed(InputStream input,String installed) throws XmlPullParserException,IOException {
        FeedPage page=new FeedPage();
        ReleaseCheck current=new ReleaseCheck(installed);
        XmlPullParser parser=Xml.newPullParser();
        parser.setInput(input,"UTF-8");
        while (parser.next()!=XmlPullParser.END_DOCUMENT) {
            if (parser.getEventType()!=XmlPullParser.START_TAG || parser.getDepth()!=3 || !"link".equals(parser.getName())) continue;
            String href=parser.getAttributeValue(null,"href");
            if (href==null || !href.startsWith(TAG_PATH)) continue;
            page.lastTag=href.substring(TAG_PATH.length());
            ReleaseCheck item=candidate(page.lastTag,current);
            if (item!=null) page.candidates.add(item);
        }
        page.candidates.sort((a,b) -> b.compareTo(a));
        return page;
    }

    static ReleaseCheck find(String installed) {
        try { return search(installed); }
        catch (IOException ignored) { return null; }
    }

    static ReleaseCheck search(String installed) throws IOException {
        if (installed==null || !VERSION.matcher(installed).matches()) return null;
        try {
            byte[] json=read(API,"application/vnd.github+json");
            return fromJson(new String(json,StandardCharsets.UTF_8),installed);
        } catch (IOException | JSONException ignored) { }
        // A page of Windows releases can precede the Android releases in the public feed.
        String after=null;
        try {
            for (int i=0;i<5;i++) {
                String path=REPO+"/releases.atom";
                if (after!=null) path+="?after="+URLEncoder.encode(after,"UTF-8");
                FeedPage page;
                try (InputStream feed=new java.io.ByteArrayInputStream(read(path,"application/atom+xml"))) {
                    page=fromFeed(feed,installed);
                }
                for (ReleaseCheck item : page.candidates) if (assetExists(item.url)) return item;
                if (page.lastTag==null || page.lastTag.equals(after)) break;
                after=page.lastTag;
            }
        } catch (XmlPullParserException failure) {
            throw new IOException("GitHub release feed unavailable",failure);
        }
        return null;
    }

    private static HttpURLConnection request(String url,String method) throws IOException {
        HttpURLConnection conn=(HttpURLConnection)new URL(url).openConnection();
        conn.setRequestMethod(method);
        conn.setInstanceFollowRedirects(false);
        conn.setConnectTimeout(5000);
        conn.setReadTimeout(5000);
        conn.setRequestProperty("User-Agent","LapDance-Android");
        return conn;
    }

    private static byte[] read(String url,String accept) throws IOException {
        HttpURLConnection conn=request(url,"GET");
        try {
            conn.setRequestProperty("Accept",accept);
            if (conn.getResponseCode()!=HttpURLConnection.HTTP_OK) throw new IOException("GitHub release feed unavailable");
            try (InputStream in=conn.getInputStream(); ByteArrayOutputStream out=new ByteArrayOutputStream()) {
                byte[] chunk=new byte[8192];
                int size;
                while ((size=in.read(chunk))!=-1) {
                    if (out.size()+size>2*1024*1024) throw new IOException("GitHub release feed too large");
                    out.write(chunk,0,size);
                }
                return out.toByteArray();
            }
        } finally { conn.disconnect(); }
    }

    private static boolean assetExists(String url) {
        try {
            HttpURLConnection conn=request(url,"HEAD");
            try {
                int status=conn.getResponseCode();
                return status==HttpURLConnection.HTTP_OK || status==HttpURLConnection.HTTP_MOVED_TEMP;
            } finally { conn.disconnect(); }
        } catch (IOException failure) { return false; }
    }
}
