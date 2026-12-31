package uk.robdh.localmusic

import android.app.Activity
import android.app.SearchManager
import android.provider.MediaStore
import android.app.AlertDialog
import android.content.ComponentName
import android.content.Intent
import android.content.pm.PackageManager
import android.content.res.ColorStateList
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.net.Uri
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.text.Editable
import android.text.TextWatcher
import android.text.TextUtils
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.view.inputmethod.InputMethodManager
import android.widget.*
import androidx.media3.common.Player
import androidx.media3.session.MediaController
import androidx.media3.session.SessionToken
import com.google.common.util.concurrent.ListenableFuture

class MainActivity:Activity(){
    private val paper=Color.rgb(250,242,230)
    private val ink=Color.rgb(26,26,26)
    private val blue=Color.rgb(18,58,205)
    private val muted=Color.rgb(107,100,93)
    private val rule=Color.rgb(222,211,198)
    private val softBlue=Color.rgb(230,232,246)
    private val handler=Handler(Looper.getMainLooper())
    private var controller:MediaController?=null
    private var pendingVoiceQuery:String?=null
    private var voiceSearchGeneration=0
    private var controllerFuture:ListenableFuture<MediaController>?=null
    private var snapshot:Snapshot?=null
    private var refreshing=false
    private var scanToken=0
    private var currentList="Main"
    private var libraryMode=false
    private var homeMode=true
    private var visibleTracks:List<Track> = emptyList()
    private var query=""
    private var ratingFilter=false
    private var christmasFilter=false
    private var searchOpen=false
    private var expanded=false
    private var wide=false
    private var dragging=false
    private var currentArtwork:String?=null
    private var currentRow:String?=null
    private var heroKey:String?=null
    private lateinit var root:LinearLayout
    private lateinit var body:LinearLayout
    private lateinit var library:LinearLayout
    private lateinit var player:ScrollView
    private lateinit var mini:LinearLayout
    private lateinit var header:LinearLayout
    private lateinit var status:TextView
    private lateinit var tabs:LinearLayout
    private lateinit var tabScroll:HorizontalScrollView
    private lateinit var sectionTitle:TextView
    private lateinit var detailBack:LinearLayout
    private lateinit var homeCaption:TextView
    private lateinit var playlistHero:FrameLayout
    private lateinit var playlistActions:LinearLayout
    private lateinit var librarySummary:TextView
    private lateinit var fastRail:FastScrollRail
    private lateinit var fastPreview:TextView
    private lateinit var trackFrame:FrameLayout
    private lateinit var trackList:ListView
    private lateinit var heroArt:ImageView
    private lateinit var heroTitle:TextView
    private lateinit var heroInfo:TextView
    private lateinit var searchBox:EditText
    private lateinit var fullTitle:TextView
    private lateinit var fullArtist:TextView
    private lateinit var miniTitle:TextView
    private lateinit var miniArtist:TextView
    private lateinit var miniArt:ImageView
    private lateinit var art:ImageView
    private lateinit var timeCurrent:TextView
    private lateinit var timeTotal:TextView
    private lateinit var seek:SeekBar
    private lateinit var miniProgress:ProgressBar
    private lateinit var play:ImageButton
    private lateinit var miniPlay:ImageButton
    private lateinit var shuffle:ImageButton
    private lateinit var repeat:ImageButton
    private lateinit var queueLabel:TextView
    private lateinit var adapter:TrackAdapter
    private val ticker=object:Runnable{override fun run(){updatePlayer();handler.postDelayed(this,500)}}

    private fun chooseFolder(){
        val intent=Intent(Intent.ACTION_OPEN_DOCUMENT_TREE).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_PERSISTABLE_URI_PERMISSION)
        MusicRepository.root(this)?.let{intent.putExtra(android.provider.DocumentsContract.EXTRA_INITIAL_URI,it)}
        startActivityForResult(intent,20)
    }
    override fun onActivityResult(requestCode:Int,resultCode:Int,data:Intent?){
        super.onActivityResult(requestCode,resultCode,data)
        if(requestCode!=20||resultCode!=RESULT_OK)return
        val uri=data?.data?:return
        try{
            contentResolver.takePersistableUriPermission(uri,Intent.FLAG_GRANT_READ_URI_PERMISSION)
            MusicRepository.setRoot(this,uri);Artwork.clear();heroKey=null;snapshot=null;visibleTracks=emptyList();adapter.notifyDataSetChanged();showHome();scan(true)
        }catch(e:Exception){status.text=getString(R.string.could_not_open_folder,e.message)}
    }
    override fun onCreate(state:Bundle?){
        super.onCreate(state)
        currentList=state?.getString("list")?:getPreferences(0).getString("list","Main")?:"Main"
        homeMode=state?.getBoolean("homeMode",true)?:true
        libraryMode=state?.getBoolean("libraryMode")?:getPreferences(0).getBoolean("library_view",currentList=="Everything")
        if(currentList=="Everything" && !getPreferences(0).contains("library_view"))currentList="Main"
        query=state?.getString("query")?:"";searchOpen=state?.getBoolean("search")?:false
        ratingFilter=state?.getBoolean("rating")?:false;christmasFilter=state?.getBoolean("christmas")?:false
        expanded=state?.getBoolean("expanded")?:false
        createUi()
        showLists()
        if(state==null)captureVoiceSearch(intent)
        else pendingVoiceQuery=state.getString("pendingVoiceQuery")
        if(MusicRepository.root(this)==null)status.setText(R.string.choose_music_folder)
        else scan()
    }
    // The legacy assistant intent is handled only once, after the controller connects.
    override fun onNewIntent(intent:Intent){
        super.onNewIntent(intent)
        setIntent(intent)
        captureVoiceSearch(intent)
        dispatchVoiceSearch()
    }
    private fun captureVoiceSearch(intent:Intent?){
        if(intent?.action==MediaStore.INTENT_ACTION_MEDIA_PLAY_FROM_SEARCH)
            pendingVoiceQuery=intent.getStringExtra(SearchManager.QUERY)?:""
    }
    private fun dispatchVoiceSearch(){
        val query=pendingVoiceQuery?:return
        val c=controller?:return
        val generation=++voiceSearchGeneration
        MusicRepository.scan(this){result->runOnUiThread{
            if(isDestroyed || controller!==c || generation!=voiceSearchGeneration)return@runOnUiThread
            pendingVoiceQuery=null
            val snap=result.getOrNull()
            val selection=snap?.let{CarBrowse.voiceSelection(it.tracks,CarBrowse.orderedLists(it.lists),query)}
            if(selection==null || selection.first.isEmpty())
                Toast.makeText(this,R.string.no_matching_media,Toast.LENGTH_SHORT).show()
            else playTracks(selection.first,selection.second,0)
        }}
    }
    override fun onSaveInstanceState(out:Bundle){
        super.onSaveInstanceState(out)
        out.putString("pendingVoiceQuery",pendingVoiceQuery)
        out.putString("list",currentList);out.putString("query",query);out.putBoolean("libraryMode",libraryMode);out.putBoolean("homeMode",homeMode)
        out.putBoolean("rating",ratingFilter);out.putBoolean("christmas",christmasFilter);out.putBoolean("expanded",expanded);out.putBoolean("search",searchOpen)
    }
    @Deprecated("Back handling for compatibility")
    override fun onBackPressed(){
        if(expanded&&!wide){expanded=false;applyLayout()}else if(searchOpen){toggleSearch(false)}else if(!homeMode){showHome()}else super.onBackPressed()
    }
    override fun onStart(){
        super.onStart()
        val token=SessionToken(this,ComponentName(this,PlaybackService::class.java))
        val future=MediaController.Builder(this,token).buildAsync()
        controllerFuture=future
        future.addListener({
            if(controllerFuture==future)runCatching{future.get()}.onSuccess{c->
                controller=c
                c.addListener(object:Player.Listener{
                    override fun onEvents(player:Player,events:Player.Events){updatePlayer()}
                    override fun onPlayerError(error:androidx.media3.common.PlaybackException){Toast.makeText(this@MainActivity,"Playback error: ${error.message}",Toast.LENGTH_LONG).show()}
                });updatePlayer();dispatchVoiceSearch()
            }
        },mainExecutor)
        handler.post(ticker)
    }
    override fun onStop(){
        handler.removeCallbacks(ticker);controllerFuture?.let(MediaController::releaseFuture);controllerFuture=null;controller=null
        super.onStop()
    }
    private fun dp(v:Int)=(v*resources.displayMetrics.density).toInt()
    private fun rounded(color:Int,radius:Int=5,stroke:Int?=null)=GradientDrawable().apply{
        setColor(color);cornerRadius=dp(radius).toFloat();stroke?.let{setStroke(dp(1),it)}
    }
    private fun ripple(color:Int,radius:Int=5,stroke:Int?=null)=RippleDrawable(ColorStateList.valueOf(0x25123ACD),rounded(color,radius,stroke),null)
    private fun vertical()=LinearLayout(this).apply{orientation=LinearLayout.VERTICAL}
    private fun horizontal()=LinearLayout(this).apply{orientation=LinearLayout.HORIZONTAL;gravity=Gravity.CENTER_VERTICAL}
    private fun label(s:String,size:Float=15f,col:Int=ink,bold:Boolean=false,condensed:Boolean=false)=TextView(this).apply{
        text=s;textSize=size;setTextColor(col);setIncludeFontPadding(false)
        typeface=Typeface.create(if(condensed)"sans-serif-condensed" else if(bold)"sans-serif-medium" else "sans-serif",if(bold&&condensed)Typeface.BOLD else Typeface.NORMAL)
    }
    private fun gap(parent:LinearLayout,n:Int){
        parent.addView(View(this),if(parent.orientation==LinearLayout.VERTICAL)LinearLayout.LayoutParams(1,dp(n))else LinearLayout.LayoutParams(dp(n),1))
    }
    private fun icon(res:Int,desc:String,size:Int=44,filled:Boolean=false,accented:Boolean=false,action:()->Unit)=ImageButton(this).apply{
        contentDescription=desc;setImageResource(res);setColorFilter(if(filled)Color.WHITE else if(accented)blue else ink)
        background=ripple(if(filled)ink else Color.TRANSPARENT,size/2)
        scaleType=ImageView.ScaleType.CENTER_INSIDE
        val pad=if(size>=60)18 else 10
        setPadding(dp(pad),dp(pad),dp(pad),dp(pad))
        layoutParams=LinearLayout.LayoutParams(dp(size),dp(size));setOnClickListener{action()}
    }
    private fun actionButton(title:String,res:Int,filled:Boolean=false,click:()->Unit)=horizontal().apply{
        gravity=Gravity.CENTER;background=ripple(if(filled)blue else paper,24,if(filled)null else ink)
        val x=ImageView(this@MainActivity).apply{setImageResource(res);setColorFilter(if(filled)Color.WHITE else ink)}
        addView(x,LinearLayout.LayoutParams(dp(18),dp(18)));gap(this,9)
        addView(label(title,13f,if(filled)Color.WHITE else ink,true).apply{letterSpacing=.09f})
        contentDescription=title;setOnClickListener{click()};isFocusable=true
    }
    private fun image(size:Int,radius:Int=5)=ImageView(this).apply{
        background=rounded(rule,radius);clipToOutline=true;setImageResource(R.drawable.art_placeholder);scaleType=ImageView.ScaleType.CENTER_CROP
        layoutParams=LinearLayout.LayoutParams(dp(size),dp(size))
    }
    private fun ruleView()=View(this).apply{setBackgroundColor(rule)}
    private fun createUi(){
        wide=resources.configuration.screenWidthDp>=650
        root=vertical().apply{setBackgroundColor(paper);setPadding(dp(16),dp(8),dp(16),dp(4));isFocusableInTouchMode=true}
        setContentView(root)
        root.setOnApplyWindowInsetsListener{v,insets->
            if(android.os.Build.VERSION.SDK_INT>=30){val ins=insets.getInsets(android.view.WindowInsets.Type.systemBars());v.setPadding(dp(16)+ins.left,dp(8)+ins.top,dp(16)+ins.right,dp(4)+ins.bottom)}
            insets
        }
        header=horizontal()
        header.addView(ImageView(this).apply{setImageResource(R.drawable.ic_music);contentDescription="Local Music"},LinearLayout.LayoutParams(dp(44),dp(44)))
        gap(header,8)
        header.addView(label("Local Music",25f,ink,true,true),LinearLayout.LayoutParams(0,-2,1f))
        header.addView(icon(R.drawable.ic_search,"Search music",44){toggleSearch(!searchOpen)})
        val menuIcon=icon(R.drawable.ic_more,"Library menu",44){}
        menuIcon.setOnClickListener{showMenu(menuIcon)};header.addView(menuIcon)
        root.addView(header);gap(root,12)
        body=if(wide)horizontal()else vertical();body.gravity=Gravity.TOP
        root.addView(body,LinearLayout.LayoutParams(-1,0,1f))
        library=vertical()
        body.addView(library,if(wide)LinearLayout.LayoutParams(0,-1,1.15f)else LinearLayout.LayoutParams(-1,0,1f))
        detailBack=horizontal().apply {
            addView(icon(R.drawable.ic_back,"Back to collections",48){showHome()})
            addView(label("Collections",15f,blue,true))
            contentDescription="Back to collections";isFocusable=true;setOnClickListener{showHome()}
        }
        library.addView(detailBack,LinearLayout.LayoutParams(-1,dp(48)))
        sectionTitle=label("YOUR MUSIC",36f,ink,true,true).apply{letterSpacing=-.025f}
        library.addView(sectionTitle);gap(library,8)
        homeCaption=label("Choose a collection to play or explore",14f,muted)
        library.addView(homeCaption,LinearLayout.LayoutParams(-1,-2).apply{bottomMargin=dp(15)})
        tabScroll=HorizontalScrollView(this).apply{
            isHorizontalScrollBarEnabled=true;isFillViewport=false;overScrollMode=View.OVER_SCROLL_IF_CONTENT_SCROLLS
            clipToPadding=false;setPadding(0,0,dp(10),dp(10))
        }
        tabs=horizontal().apply{gravity=Gravity.TOP}
        tabScroll.addView(tabs,FrameLayout.LayoutParams(-2,-2))
        library.addView(tabScroll,LinearLayout.LayoutParams(-1,-2))
        gap(library,12)
        searchBox=EditText(this).apply{
            hint="Search songs, artists or tags";setHintTextColor(muted);setTextColor(ink);textSize=14f
            isSingleLine=true;background=rounded(paper,5,rule);setPadding(dp(12),0,dp(12),0);setText(query);visibility=if(searchOpen)View.VISIBLE else View.GONE
            addTextChangedListener(object:TextWatcher{
                override fun beforeTextChanged(s:CharSequence?,start:Int,count:Int,after:Int){}
                override fun onTextChanged(s:CharSequence?,start:Int,before:Int,count:Int){query=s.toString();showTracks()}
                override fun afterTextChanged(s:Editable?){}
            })
        }
        library.addView(searchBox,LinearLayout.LayoutParams(-1,dp(46)).apply{bottomMargin=dp(8)})
        librarySummary=label("All indexed tracks",14f,muted).apply{visibility=View.GONE;setPadding(0,0,0,dp(10))}
        library.addView(librarySummary)
        val hero=FrameLayout(this).apply{background=rounded(Color.rgb(49,69,111),6);clipToOutline=true}
        playlistHero=hero
        heroArt=ImageView(this).apply{scaleType=ImageView.ScaleType.CENTER_CROP}
        hero.addView(heroArt,FrameLayout.LayoutParams(-1,-1))
        hero.addView(View(this).apply{background=GradientDrawable(GradientDrawable.Orientation.LEFT_RIGHT,intArrayOf(0xD9001028.toInt(),0x600D172D,0x15000000))},FrameLayout.LayoutParams(-1,-1))
        val heroContent=horizontal().apply{setPadding(dp(15),dp(10),dp(14),dp(10))}
        val titles=vertical()
        titles.addView(label("PLAYLIST",10f,Color.WHITE,true).apply{letterSpacing=.25f})
        gap(titles,4);heroTitle=label(currentList.uppercase(),35f,Color.WHITE,true,true).apply{maxLines=1;ellipsize=TextUtils.TruncateAt.END}
        titles.addView(heroTitle);gap(titles,5);heroInfo=label("",12f,Color.WHITE).apply{letterSpacing=.04f};titles.addView(heroInfo)
        heroContent.addView(titles,LinearLayout.LayoutParams(0,-2,1f))
        val heroPlay=icon(R.drawable.ic_play,"Play selected playlist",44){startList(false)}.apply{setColorFilter(ink);background=ripple(paper,22)}
        heroContent.addView(heroPlay)
        hero.addView(heroContent,FrameLayout.LayoutParams(-1,-1))
        library.addView(hero,LinearLayout.LayoutParams(-1,dp(115)));gap(library,11)
        val actions=horizontal()
        playlistActions=actions
        actions.addView(actionButton("PLAY",R.drawable.ic_play,true){startList(false)},LinearLayout.LayoutParams(0,dp(43),1f));gap(actions,8)
        actions.addView(actionButton("SHUFFLE",R.drawable.ic_shuffle){startList(true)},LinearLayout.LayoutParams(0,dp(43),1f))
        library.addView(actions);gap(library,6)
        status=label("",11f,muted)
        library.addView(status);gap(library,6)
        trackList=ListView(this).apply{divider=null;dividerHeight=0;isVerticalScrollBarEnabled=false;clipToPadding=false;selector=rounded(Color.TRANSPARENT)}
        adapter=TrackAdapter();trackList.adapter=adapter
        trackFrame=FrameLayout(this)
        trackList.setPaddingRelative(0,0,dp(26),0)
        trackFrame.addView(trackList,FrameLayout.LayoutParams(-1,-1))
        fastPreview=label("",16f,Color.WHITE,true).apply{
            gravity=Gravity.CENTER;background=rounded(blue,10);visibility=View.GONE
            minWidth=dp(94);setPadding(dp(10),0,dp(10),0);isSingleLine=true
            importantForAccessibility=View.IMPORTANT_FOR_ACCESSIBILITY_NO
        }
        trackFrame.addView(fastPreview,FrameLayout.LayoutParams(-2,dp(44),Gravity.TOP or Gravity.END).apply{marginEnd=dp(30)})
        fastRail=FastScrollRail(this,blue,rule){fraction,active,y->
            if(active){
                val index=LibraryCore.fastScrollIndex(visibleTracks.size,fraction)
                if(index>=0){
                    trackList.setSelection(index)
                    fastPreview.text=LibraryCore.scrollPosition(index,visibleTracks.size)
                    val lp=fastPreview.layoutParams as FrameLayout.LayoutParams
                    lp.topMargin=(y-dp(22)).coerceIn(0,(trackFrame.height-dp(44)).coerceAtLeast(0))
                    fastPreview.layoutParams=lp;fastPreview.visibility=View.VISIBLE
                }
            }else fastPreview.visibility=View.GONE
        }
        trackFrame.addView(fastRail,FrameLayout.LayoutParams(dp(26),-1,Gravity.END))
        trackList.setOnScrollListener(object:AbsListView.OnScrollListener{
            override fun onScrollStateChanged(view:AbsListView?,state:Int){}
            override fun onScroll(view:AbsListView?,first:Int,visible:Int,total:Int){
                if(!fastRail.isDragging){
                    val maxFirst=(total-visible).coerceAtLeast(1)
                    fastRail.update(first.toFloat()/maxFirst,if(total>0)visible.toFloat()/total else 1f,total>visible)
                }
            }
        })
        library.addView(trackFrame,LinearLayout.LayoutParams(-1,0,1f))
        trackList.setOnItemClickListener{_,_,position,_->startTrack(position)}
        trackList.setOnItemLongClickListener{_,_,position,_->visibleTracks.getOrNull(position)?.let{showTrackOptions(it)};true}
        if(wide)gap(body,18)
        player=ScrollView(this).apply{isFillViewport=true;isVerticalScrollBarEnabled=false}
        body.addView(player,if(wide)LinearLayout.LayoutParams(0,-1,1f)else LinearLayout.LayoutParams(-1,0,1f))
        buildPlayer()
        buildMini()
        applyLayout()
        root.requestFocus()
    }
    private fun toggleSearch(show:Boolean){
        if(show && homeMode) openDetail(null)
        searchOpen=show;searchBox.visibility=if(show)View.VISIBLE else View.GONE
        if(show){searchBox.requestFocus();(getSystemService(INPUT_METHOD_SERVICE) as InputMethodManager).showSoftInput(searchBox,InputMethodManager.SHOW_IMPLICIT)}
        else{(getSystemService(INPUT_METHOD_SERVICE) as InputMethodManager).hideSoftInputFromWindow(searchBox.windowToken,0);searchBox.setText("");root.requestFocus()}
    }
    // Component state is the persisted preference. The playback service and
    // phone activity remain enabled, and the running playback process survives.
    private val carTemplateComponent get()=ComponentName(this,LocalMusicCarService::class.java)
    private fun forceLegacyCarUi():Boolean = when(packageManager.getComponentEnabledSetting(carTemplateComponent)) {
        PackageManager.COMPONENT_ENABLED_STATE_DISABLED,
        PackageManager.COMPONENT_ENABLED_STATE_DISABLED_USER,
        PackageManager.COMPONENT_ENABLED_STATE_DISABLED_UNTIL_USED->true
        else->false
    }
    private fun setForceLegacyCarUi(force:Boolean) {
        runCatching {
            packageManager.setComponentEnabledSetting(carTemplateComponent,
                if(force)PackageManager.COMPONENT_ENABLED_STATE_DISABLED else PackageManager.COMPONENT_ENABLED_STATE_DEFAULT,
                PackageManager.DONT_KILL_APP)
        }.onSuccess {
            Toast.makeText(this,if(force)"Legacy Android Auto UI selected. Reconnect Android Auto."
                else "Automatic Android Auto UI selected. Reconnect Android Auto.",Toast.LENGTH_LONG).show()
        }.onFailure {
            Toast.makeText(this,"Couldn't change Android Auto UI",Toast.LENGTH_LONG).show()
        }
    }
    private fun showMenu(anchor:View){
        PopupMenu(this,anchor).apply{
            menu.add(0,1,0,"Choose Music folder");menu.add(0,2,0,"Refresh library")
            menu.add(0,3,0,"Rated 3 or above").setCheckable(true).isChecked=ratingFilter
            menu.add(0,4,0,"Christmas tracks only").setCheckable(true).isChecked=christmasFilter
            menu.add(0,6,0,"View queue")
            menu.add(0,7,0,"Force legacy Android Auto UI").setCheckable(true).isChecked=forceLegacyCarUi()
            setOnMenuItemClickListener{item->when(item.itemId){
                1->chooseFolder()
                2->{Artwork.clear();heroKey=null;scan(true)}
                3->{if(homeMode)openDetail(null);ratingFilter=!ratingFilter;showTracks()}
                4->{if(homeMode)openDetail(null);christmasFilter=!christmasFilter;showTracks()}
                6->showQueue()
                7->setForceLegacyCarUi(!forceLegacyCarUi())
            };true};show()
        }
    }
    private fun showTrackOptions(t:Track){
        AlertDialog.Builder(this).setTitle(t.title).setItems(arrayOf("Add to queue","Track information")){_,i->
            if(i==0){controller?.addMediaItem(MusicRepository.item(t));Toast.makeText(this,"Added to queue",Toast.LENGTH_SHORT).show()}
            else{
                val info=t.tags.entries.joinToString("\n"){(k,v)->"$k = ${v.joinToString(" / ")}"}
                AlertDialog.Builder(this).setTitle(t.title).setMessage(info.ifBlank{t.path}).setPositiveButton("Done",null).show()
            }
        }.show()
    }
    private fun buildPlayer(){
        val pane=vertical().apply{setPadding(if(wide)dp(12)else 0,0,if(wide)dp(6)else 0,dp(10))}
        player.addView(pane,FrameLayout.LayoutParams(-1,-2))
        val titleRow=horizontal()
        val collapse=icon(R.drawable.ic_collapse,"Back to library",44){expanded=false;applyLayout()}
        if(wide)collapse.visibility=View.INVISIBLE
        titleRow.addView(collapse)
        titleRow.addView(label("NOW PLAYING",13f,ink,true).apply{letterSpacing=.20f;gravity=Gravity.CENTER},LinearLayout.LayoutParams(0,-2,1f))
        titleRow.addView(icon(R.drawable.ic_queue,"View queue",44){showQueue()})
        pane.addView(titleRow);gap(pane,13)
        val artSize=if(wide)minOf(420,(resources.configuration.screenWidthDp-112)/2)else resources.configuration.screenWidthDp-42
        art=image(artSize.coerceAtLeast(160),5).apply{scaleType=ImageView.ScaleType.FIT_CENTER;background=rounded(rule,5)}
        pane.addView(art,LinearLayout.LayoutParams(dp(artSize.coerceAtLeast(160)),dp(artSize.coerceAtLeast(160))).apply{gravity=Gravity.CENTER_HORIZONTAL})
        gap(pane,18)
        fullTitle=label("Nothing playing",31f,ink,true).apply{maxLines=2;ellipsize=TextUtils.TruncateAt.END}
        fullArtist=label("Select a track",18f,muted).apply{maxLines=2;ellipsize=TextUtils.TruncateAt.END}
        pane.addView(fullTitle);gap(pane,5);pane.addView(fullArtist);gap(pane,24)
        seek=SeekBar(this).apply{
            max=1000;progressTintList=ColorStateList.valueOf(blue);progressBackgroundTintList=ColorStateList.valueOf(rule);thumbTintList=ColorStateList.valueOf(blue)
            setPadding(0,0,0,0);splitTrack=false
            setOnSeekBarChangeListener(object:SeekBar.OnSeekBarChangeListener{
                override fun onProgressChanged(s:SeekBar?,p:Int,user:Boolean){}
                override fun onStartTrackingTouch(s:SeekBar?){dragging=true}
                override fun onStopTrackingTouch(s:SeekBar?){controller?.let{if(it.duration>0)it.seekTo(it.duration*progress/1000)};dragging=false}
            })
        }
        pane.addView(seek,LinearLayout.LayoutParams(-1,dp(26)))
        val timeRow=horizontal();timeCurrent=label("0:00",13f,muted);timeTotal=label("0:00",13f,muted)
        timeRow.addView(timeCurrent,LinearLayout.LayoutParams(0,-2,1f));timeRow.addView(timeTotal)
        pane.addView(timeRow);gap(pane,18)
        val controls=horizontal().apply{gravity=Gravity.CENTER}
        shuffle=icon(R.drawable.ic_shuffle,"Shuffle off",44){controller?.let{it.shuffleModeEnabled=!it.shuffleModeEnabled}}
        repeat=icon(R.drawable.ic_repeat,"Repeat off",44){controller?.let{it.repeatMode=(it.repeatMode+1)%3}}
        val prev=icon(R.drawable.ic_previous,"Previous",44){controller?.seekToPreviousMediaItem()}
        val next=icon(R.drawable.ic_next,"Next",44){controller?.seekToNextMediaItem()}
        play=icon(R.drawable.ic_play,"Play",68,true){togglePlayback()}
        for(button in listOf(shuffle,prev,play,next,repeat)){
            controls.addView(button)
            if(button!=repeat)controls.addView(View(this),LinearLayout.LayoutParams(0,1,1f))
        }
        pane.addView(controls);gap(pane,23)
        val q=horizontal().apply{gravity=Gravity.CENTER;contentDescription="View queue";setOnClickListener{showQueue()}}
        q.addView(ImageView(this).apply{setImageResource(R.drawable.ic_queue);setColorFilter(ink)},LinearLayout.LayoutParams(dp(22),dp(22)))
        gap(q,9);queueLabel=label("QUEUE",12f,ink,true).apply{letterSpacing=.14f};q.addView(queueLabel)
        pane.addView(q,LinearLayout.LayoutParams(-1,dp(45)))
    }
    private fun buildMini(){
        mini=vertical().apply{setBackgroundColor(paper)}
        miniProgress=ProgressBar(this,null,android.R.attr.progressBarStyleHorizontal).apply{
            max=1000;progressTintList=ColorStateList.valueOf(blue);progressBackgroundTintList=ColorStateList.valueOf(rule);minimumHeight=dp(2)
        }
        mini.addView(miniProgress,LinearLayout.LayoutParams(-1,dp(3)))
        val info=horizontal().apply{setPadding(0,dp(8),0,dp(5))}
        miniArt=image(47,5);info.addView(miniArt);gap(info,12)
        val labels=vertical()
        miniTitle=label("Nothing playing",15f,ink,true).apply{maxLines=1;ellipsize=TextUtils.TruncateAt.END}
        miniArtist=label("Select a track",13f,muted).apply{maxLines=1;ellipsize=TextUtils.TruncateAt.END}
        labels.addView(miniTitle);gap(labels,4);labels.addView(miniArtist)
        info.addView(labels,LinearLayout.LayoutParams(0,-2,1f))
        miniPlay=icon(R.drawable.ic_play,"Play",44){togglePlayback()};info.addView(miniPlay)
        val open={expanded=true;applyLayout()}
        miniArt.setOnClickListener{open()};labels.setOnClickListener{open()};info.setOnClickListener{open()}
        mini.addView(info)
        root.addView(mini)
    }
    private fun applyLayout(){
        library.visibility=if(!wide&&expanded)View.GONE else View.VISIBLE
        player.visibility=if(wide||expanded)View.VISIBLE else View.GONE
        header.visibility=if(!wide&&expanded)View.GONE else View.VISIBLE
        mini.visibility=if(wide||expanded)View.GONE else View.VISIBLE
        currentArtwork=null;updatePlayer()
    }
    private fun scan(force:Boolean=false){
        val token=++scanToken
        val started=android.os.SystemClock.elapsedRealtime()
        refreshing=true
        status.text=if(snapshot==null)"Loading local library…" else "Checking for changes…"
        fun apply(snap:Snapshot, preserveScroll:Boolean) {
            val changed=snapshot!=snap
            snapshot=snap
            if(snap.lists.none{it.name==currentList})currentList=LibraryCore.playlistNames(snap.lists).firstOrNull()?:"Main"
            if(changed)showLists()
            showTracks(!preserveScroll)
        }
        MusicRepository.scan(this){result->runOnUiThread{
            if(isDestroyed||token!=scanToken)return@runOnUiThread
            result.onSuccess{snap->
                apply(snap,snapshot!=null)
                android.util.Log.i("LocalMusicStartup","Library populated in " + (android.os.SystemClock.elapsedRealtime()-started) + " ms; " + visibleTracks.size + " songs")
                MusicRepository.refresh(this,force){updated->runOnUiThread{
                    if(isDestroyed||token!=scanToken)return@runOnUiThread
                    refreshing=false
                    updated.onSuccess{apply(it,true)}
                        .onFailure{status.setText(R.string.saved_library_refresh_failed)}
                }}
            }.onFailure{refreshing=false;status.text=getString(R.string.could_not_read_library,it.message)}
        }}
    }
    private fun openDetail(collection:HomeCollection?) {
        homeMode=false
        libraryMode=collection==null || collection.isLibrary
        if(!libraryMode)currentList=collection!!.title
        getPreferences(0).edit().putBoolean("library_view",libraryMode).putString("list",currentList).apply()
        showLists();showTracks()
    }

    private fun showHome() {
        if(searchOpen)toggleSearch(false)
        homeMode=true
        showLists();showTracks()
    }

    /** Two independent playback controls; tapping the card opens the collection. */
    private fun cardAction(title:String,res:Int,description:String,primary:Boolean=false,click:()->Unit)=vertical().apply{
        gravity=Gravity.CENTER;background=ripple(if(primary)blue else paper,10)
        val tone=if(primary)Color.WHITE else ink
        addView(ImageView(this@MainActivity).apply{
            setImageResource(res);setColorFilter(tone);importantForAccessibility=View.IMPORTANT_FOR_ACCESSIBILITY_NO
        },LinearLayout.LayoutParams(dp(23),dp(23)))
        gap(this,3)
        addView(label(title,10f,tone,true).apply{
            gravity=Gravity.CENTER;importantForAccessibility=View.IMPORTANT_FOR_ACCESSIBILITY_NO
        })
        contentDescription=description;isFocusable=true;setOnClickListener{click()}
    }

    private fun collectionCard(collection:HomeCollection,width:Int):FrameLayout {
        val tile=FrameLayout(this).apply{
            background=rounded(rule,12);clipToOutline=true
            contentDescription="View "+collection.title
            isFocusable=true;setOnClickListener{openDetail(collection)}
        }
        val image=ImageView(this).apply{
            setImageResource(if(collection.isLibrary)R.drawable.car_library else R.drawable.car_playlist)
            scaleType=ImageView.ScaleType.CENTER_CROP
            importantForAccessibility=View.IMPORTANT_FOR_ACCESSIBILITY_NO
        }
        tile.addView(image,FrameLayout.LayoutParams(-1,-1))
        collection.artwork?.let{artwork ->
            Artwork.loadPlaylist(this,artwork,dp(width).coerceIn(128,640)){bitmap ->
                if(!isDestroyed&&bitmap!=null)image.setImageBitmap(bitmap)
            }
        }
        val shade=View(this).apply{
            background=GradientDrawable(GradientDrawable.Orientation.TOP_BOTTOM,intArrayOf(0x00000000,0x22000000,0xDF0A1226.toInt(),0xF10A1226.toInt()))
            importantForAccessibility=View.IMPORTANT_FOR_ACCESSIBILITY_NO
        }
        tile.addView(shade,FrameLayout.LayoutParams(-1,-1))
        val bottom=vertical().apply{setPadding(dp(13),0,dp(13),dp(12))}
        bottom.addView(label(collection.title,25f,Color.WHITE,true,true).apply{
            maxLines=1;ellipsize=TextUtils.TruncateAt.END
        })
        gap(bottom,3)
        bottom.addView(label(if(collection.isLibrary)"ALL INDEXED MUSIC · "+collection.tracks.size+" SONGS" else collection.tracks.size.toString()+" SONGS",11f,Color.WHITE,true).apply{
            letterSpacing=.05f;maxLines=1;ellipsize=TextUtils.TruncateAt.END
        })
        gap(bottom,11)
        val actions=horizontal()
        actions.addView(cardAction("PLAY",R.drawable.ic_play,"Play all "+collection.title,true){playCollection(collection,false)},LinearLayout.LayoutParams(0,dp(56),1f))
        gap(actions,7)
        actions.addView(cardAction("SHUFFLE",R.drawable.ic_shuffle,"Shuffle all "+collection.title){playCollection(collection,true)},LinearLayout.LayoutParams(0,dp(56),1f))
        bottom.addView(actions,LinearLayout.LayoutParams(-1,-2))
        tile.addView(bottom,FrameLayout.LayoutParams(-1,-2,Gravity.BOTTOM))
        return tile
    }

    private fun showLists(){
        detailBack.visibility=if(homeMode)View.GONE else View.VISIBLE
        sectionTitle.text=if(homeMode)"YOUR MUSIC" else "LIBRARY"
        sectionTitle.visibility=if(homeMode||libraryMode)View.VISIBLE else View.GONE
        homeCaption.visibility=if(homeMode)View.VISIBLE else View.GONE
        tabScroll.visibility=if(homeMode)View.VISIBLE else View.GONE
        searchBox.visibility=if(!homeMode&&searchOpen)View.VISIBLE else View.GONE
        playlistHero.visibility=if(!homeMode&&!libraryMode)View.VISIBLE else View.GONE
        playlistActions.visibility=if(!homeMode&&!libraryMode)View.VISIBLE else View.GONE
        librarySummary.visibility=if(!homeMode&&libraryMode)View.VISIBLE else View.GONE
        trackFrame.visibility=if(homeMode)View.GONE else View.VISIBLE
        if(!homeMode)return
        val oldX=tabScroll.scrollX
        tabs.removeAllViews()
        val snap=snapshot?:return
        val available=if(wide)(resources.configuration.screenWidthDp*.53f).toInt()-44 else resources.configuration.screenWidthDp-66
        val cardWidth=available.coerceIn(208,250)
        val cardHeight=minOf(cardWidth,(resources.configuration.screenHeightDp-(if(wide)155 else 220)).coerceAtLeast(170))
        PhoneHome.collections(snap).forEachIndexed{index,collection->
            if(index>0)gap(tabs,12)
            tabs.addView(collectionCard(collection,cardWidth),LinearLayout.LayoutParams(dp(cardWidth),dp(cardHeight)))
        }
        tabScroll.post{tabScroll.scrollTo(oldX,0)}
    }

    private fun showTracks(resetScroll:Boolean=true){
        if(!::trackList.isInitialized)return
        val snap=snapshot?:return
        if(homeMode){visibleTracks=emptyList();adapter.notifyDataSetChanged();status.text=resources.getQuantityString(R.plurals.indexed_songs,snap.tracks.size,snap.tracks.size,if(refreshing)getString(R.string.status_checking_changes)else "");return}
        val priorIndex=trackList.firstVisiblePosition
        val priorUri=visibleTracks.getOrNull(priorIndex)?.uri
        val priorTop=trackList.getChildAt(0)?.top?:0
        val list=if(libraryMode)null else snap.lists.firstOrNull{it.name==currentList}
        val base=PhoneHome.detailTracks(snap,currentList,libraryMode)
        val filtered=if(!ratingFilter&&!christmasFilter&&query.isBlank())base
            else NativeCore.phoneFilter(base,query,ratingFilter,christmasFilter)
        visibleTracks=filtered
        librarySummary.text=resources.getQuantityString(R.plurals.indexed_tracks,snap.tracks.size,snap.tracks.size)
        heroTitle.text=currentList.uppercase()
        // The hero describes the complete collection; its Play/Shuffle actions
        // are intentionally not filtered. The status line shows visible results.
        val total=base.sumOf{it.durationMs.coerceAtLeast(0)}
        heroInfo.text=resources.getQuantityString(R.plurals.hero_song_count,base.size,base.size,if(total>0)getString(R.string.status_detail,durationLong(total))else "")
        val art=list?.artwork
        val artKey=art?.cacheKey ?: "generic:$currentList"
        if(!libraryMode && artKey!=heroKey) {
            heroKey=artKey
            heroArt.setImageResource(R.drawable.car_playlist)
            if(art!=null)Artwork.loadPlaylist(this,art,720){bmp->
                if(heroKey==artKey&&!isDestroyed&&bmp!=null)heroArt.setImageBitmap(bmp)
            }
        }
        val errors=list?.missing?.size?:0
        val filters=buildList<String>{if(ratingFilter)add("★ 3+");if(christmasFilter)add("Christmas only")}
        status.text=resources.getQuantityString(R.plurals.track_status,visibleTracks.size,visibleTracks.size,if(errors>0)resources.getQuantityString(R.plurals.status_unresolved,errors,errors)else "",if(snap.errors.isNotEmpty())resources.getQuantityString(R.plurals.status_tag_errors,snap.errors.size,snap.errors.size)else "",if(filters.isNotEmpty())getString(R.string.status_detail,filters.joinToString(" · "))else "")
        if(refreshing)status.append(getString(R.string.status_checking_changes))
        adapter.notifyDataSetChanged()
        if(resetScroll)trackList.setSelection(0)
        else if(visibleTracks.isNotEmpty()){
            val next=visibleTracks.indexOfFirst{it.uri==priorUri}.let{if(it<0)priorIndex.coerceIn(0,visibleTracks.lastIndex)else it}
            trackList.setSelectionFromTop(next,priorTop)
        }
        fastPreview.visibility=View.GONE
    }
    private inner class TrackAdapter:BaseAdapter(){
        override fun getCount()=visibleTracks.size
        override fun getItem(position:Int)=visibleTracks[position]
        override fun getItemId(position:Int)=position.toLong()
        private inner class Holder(val art:ImageView,val title:TextView,val detail:TextView,val time:TextView,val more:ImageButton)
        override fun getView(position:Int,convertView:View?,parent:ViewGroup):View{
            val row:LinearLayout;val h:Holder
            if(convertView==null){
                row=horizontal().apply{setPadding(dp(2),dp(5),0,dp(5));minimumHeight=dp(59);descendantFocusability=ViewGroup.FOCUS_BLOCK_DESCENDANTS}
                val thumb=image(49,5);row.addView(thumb);gap(row,11)
                val labels=vertical()
                val title=label("",15f,ink,true).apply{maxLines=1;ellipsize=TextUtils.TruncateAt.END}
                val detail=label("",13f,muted).apply{maxLines=1;ellipsize=TextUtils.TruncateAt.END}
                labels.addView(title);gap(labels,4);labels.addView(detail)
                row.addView(labels,LinearLayout.LayoutParams(0,-2,1f));gap(row,8)
                val time=label("",12f,muted);row.addView(time)
                val more=icon(R.drawable.ic_more,"Track options",36){}.apply{isFocusable=false;isFocusableInTouchMode=false}
                row.addView(more);h=Holder(thumb,title,detail,time,more);row.tag=h
            }else{row=convertView as LinearLayout;h=row.tag as Holder}
            val t=getItem(position);val playing=t.uri==currentRow
            row.background=if(playing)rounded(softBlue,5)else ripple(paper,5)
            h.title.text=t.title;h.title.setTextColor(if(playing)blue else ink)
            h.detail.text=getString(R.string.track_detail,t.artist,t.rating?.let{getString(R.string.status_rating,it)}?:"",if(t.christmas)getString(R.string.status_christmas)else "")
            h.time.text=if(t.durationMs>0)duration(t.durationMs)else""
            h.more.setOnClickListener{showTrackOptions(t)}
            h.art.tag=t.uri;h.art.setImageResource(R.drawable.art_placeholder)
            Artwork.load(this@MainActivity,t.uri,dp(100)){bmp->if(h.art.tag==t.uri&&bmp!=null)h.art.setImageBitmap(bmp)}
            return row
        }
    }
    private fun togglePlayback(){
        controller?.let{
            if(it.isPlaying)it.pause()
            // A very early press during cold restore must resume the saved queue,
            // not replace it with the first song of the currently browsed collection.
            else if(it.mediaItemCount>0 || PlaybackResumeStore.read(this)?.let { saved ->
                val indexed=snapshot?.tracks
                indexed==null || PlaybackRestoration.resolve(saved,indexed,MusicRepository.root(this)?.toString())!=null
            }==true)it.play()
            else if(homeMode) {
                snapshot?.let{snap ->
                    val collections=PhoneHome.collections(snap)
                    (collections.firstOrNull{!it.isLibrary&&it.title==currentList} ?: collections.lastOrNull())?.let{playCollection(it,false)}
                }
            }else startList(false)
        }
    }

    /** Home actions intentionally queue the complete collection without moving the browsing view. */
    private fun playCollection(collection:HomeCollection,shuffled:Boolean){
        if(collection.tracks.isEmpty())return
        if(!collection.isLibrary){
            currentList=collection.title
            getPreferences(0).edit().putString("list",currentList).apply()
        }
        playTracks(collection.tracks,collection.title,0,shuffled)
    }

    private fun playTracks(tracks:List<Track>,source:String,position:Int,shuffled:Boolean?=null){
        val c=controller?:return;if(tracks.isEmpty()||position !in tracks.indices)return
        // Source and requested shuffle are applied atomically to the newly resolved queue.
        val items=tracks.mapIndexed { i,track ->
            val item=MusicRepository.item(track)
            if(i==0)item.buildUpon().setRequestMetadata(item.requestMetadata.buildUpon()
                .setExtras(Bundle().apply{
                    putString(CarBrowse.QUEUE_SOURCE_KEY,source)
                    if(shuffled!=null)putBoolean(CarBrowse.QUEUE_SHUFFLE_KEY,shuffled)
                }).build()).build()
            else item
        }
        c.setMediaItems(items,position,0L);c.prepare();c.play()
    }

    private fun collectionSource()=if(libraryMode)"Library" else currentList

    // An individual selection uses the exact visible occurrence; collection actions ignore filters.
    private fun startTrack(position:Int){
        PhoneHome.selectedTrackQueue(visibleTracks,position,collectionSource(),query,ratingFilter||christmasFilter)?.let{
            playTracks(it.tracks,it.title,it.position)
        }
    }
    private fun startList(shuffled:Boolean){
        val snap=snapshot?:return
        PhoneHome.collectionQueue(snap,currentList,libraryMode)?.let{playTracks(it.tracks,it.title,it.position,shuffled)}
    }

    private fun showQueue(){
        val c=controller?:return
        val titles=Array(c.mediaItemCount){i->c.getMediaItemAt(i).mediaMetadata.title?.toString()?:"Track ${i+1}"}
        AlertDialog.Builder(this).setTitle("Queue · ${titles.size} songs").setItems(titles){_,i->c.seekTo(i,0);c.play()}.setNegativeButton("Close",null).show()
    }
    private fun duration(ms:Long):String{val s=ms.coerceAtLeast(0)/1000;return "%d:%02d".format(s/60,s%60)}
    private fun durationLong(ms:Long):String{val m=ms/60000;return if(m>=60)"${m/60} H ${m%60} M"else"$m MIN"}
    // Render the controller's actual state, never optimistic tap state. Avoid
    // replacing drawables every 500 ms so ripples/focus are not interrupted.
    private fun renderModeToggle(button:ImageButton,mode:Int,iconRes:Int,description:String){
        if(button.tag==mode)return
        button.tag=mode
        val selected=mode!=0
        button.isSelected=selected
        button.setImageResource(iconRes)
        button.setColorFilter(if(selected)Color.WHITE else ink)
        button.background=RippleDrawable(
            ColorStateList.valueOf(if(selected)0x40FFFFFF else 0x25123ACD),
            rounded(if(selected)blue else paper,10,if(selected)null else rule),null)
        button.contentDescription=description
        button.tooltipText=description
    }
    private fun updatePlayer(){
        val c=controller?:return;val md=c.mediaMetadata
        val title=md.title?:"Nothing playing";val artist=md.artist?:"Choose a track"
        fullTitle.text=title;fullArtist.text=artist;miniTitle.text=title;miniArtist.text=artist
        val p=if(c.isPlaying)R.drawable.ic_pause else R.drawable.ic_play
        for(b in listOf(play,miniPlay)){b.setImageResource(p);b.contentDescription=if(c.isPlaying)"Pause"else"Play"}
        renderModeToggle(shuffle,if(c.shuffleModeEnabled)1 else 0,R.drawable.ic_shuffle,if(c.shuffleModeEnabled)"Shuffle on" else "Shuffle off")
        renderModeToggle(repeat,c.repeatMode,if(c.repeatMode==Player.REPEAT_MODE_ONE)R.drawable.ic_repeat_one else R.drawable.ic_repeat,
            when(c.repeatMode){Player.REPEAT_MODE_ONE->"Repeat one";Player.REPEAT_MODE_ALL->"Repeat all";else->"Repeat off"})
        queueLabel.text=if(c.mediaItemCount>0)"QUEUE · ${c.mediaItemCount} TRACKS" else "QUEUE"
        val d=c.duration.coerceAtLeast(0);val progress=if(d>0)(c.currentPosition*1000/d).toInt().coerceIn(0,1000)else 0
        if(!dragging)seek.progress=progress
        miniProgress.progress=progress;timeCurrent.text=duration(c.currentPosition);timeTotal.text=duration(d)
        val key=c.currentMediaItem?.mediaId
        if(key!=currentRow){currentRow=key;if(::adapter.isInitialized)adapter.notifyDataSetChanged()}
        if(key!=currentArtwork){
            currentArtwork=key;art.setImageResource(R.drawable.art_placeholder);miniArt.setImageResource(R.drawable.art_placeholder)
            if(key!=null)Artwork.load(this,key,900){bmp->if(!isDestroyed&&currentArtwork==key&&bmp!=null){art.setImageBitmap(bmp);miniArt.setImageBitmap(bmp)}}
        }
    }
}
