package com.voidstrap.android;

import android.content.Context;

import org.json.JSONException;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;
import java.util.Collections;
import java.util.HashMap;
import java.util.HashSet;
import java.util.Iterator;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.Set;

final class SearchWords {
    private static final String FILE = "search/SearchWords.json";
    private static final double SAME = 0.88;
    private static final double RELATED = 0.6;

    static final SearchWords EMPTY = new SearchWords();
    private static volatile SearchWords loaded;

    private final Map<String, Map<String, Double>> targets = new HashMap<>();
    private final Set<String> fillers = new HashSet<>();

    static SearchWords load(Context c) {
        SearchWords ready = loaded;
        if (ready != null) return ready;
        try (InputStream in = c.getAssets().open(FILE)) {
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] part = new byte[8192];
            for (int n = in.read(part); n > 0; n = in.read(part)) out.write(part, 0, n);
            ready = new SearchWords();
            ready.read(new JSONObject(new String(out.toByteArray(), StandardCharsets.UTF_8)));
            loaded = ready;
            return ready;
        } catch (IOException | JSONException e) {
            return EMPTY;
        }
    }

    private void read(JSONObject root) throws JSONException {
        Map<String, String[]> groups = new HashMap<>();
        JSONObject meanings = root.getJSONObject("meanings");
        for (Iterator<String> i = meanings.keys(); i.hasNext(); ) {
            String name = i.next();
            String[] words = split(name);
            for (String word : words) if (!groups.containsKey(word)) groups.put(word, words);
            add(words, words, SAME);
            add(split(meanings.getString(name)), words, SAME);
        }
        JSONObject related = root.getJSONObject("related");
        for (Iterator<String> i = related.keys(); i.hasNext(); ) {
            String name = i.next();
            for (String target : split(related.getString(name))) {
                String[] group = groups.get(target);
                add(split(name), group == null ? new String[]{target} : group, RELATED);
            }
        }
        Collections.addAll(fillers, split(root.getString("fillers")));
    }

    private static String[] split(String list) {
        String[] words = list.split(",");
        for (int i = 0; i < words.length; i++) words[i] = SearchText.fold(words[i]);
        return words;
    }

    private void add(String[] triggers, String[] words, double closeness) {
        for (String trigger : triggers) {
            Map<String, Double> known = targets.get(trigger);
            if (known == null) targets.put(trigger, known = new LinkedHashMap<>());
            for (String word : words) {
                Double old = known.get(word);
                if (!word.equals(trigger) && (old == null || old < closeness)) known.put(word, closeness);
            }
        }
    }

    boolean filler(String word) {
        return fillers.contains(word);
    }

    Map<String, Double> meanings(String phrase) {
        Map<String, Double> known = targets.get(phrase);
        return known == null ? Collections.emptyMap() : known;
    }
}
