package uk.robdh.localmusic

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.view.MotionEvent
import android.view.View

/** A positional scrubber for both chronological and alphabetical track lists. */
// Constructed programmatically with a required jump callback; never inflated from XML.
@SuppressLint("ViewConstructor")
class FastScrollRail(
    context:Context, private val accent:Int, private val track:Int,
    private val onJump:(fraction:Float,active:Boolean,y:Int)->Unit
):View(context){
    private val paint=Paint(Paint.ANTI_ALIAS_FLAG)
    private val density=resources.displayMetrics.density
    private var progress=0f
    private var visibleFraction=1f
    private var available=false
    private var grabOffset=0f
    var isDragging=false
        private set

    init {
        contentDescription="Fast scroll"
        importantForAccessibility=IMPORTANT_FOR_ACCESSIBILITY_NO
        isClickable=true
    }
    private fun dp(value:Float)=value*density
    private fun railHeight()=(height-dp(12f)).coerceAtLeast(0f)
    private fun thumbHeight()=maxOf(dp(28f),railHeight()*visibleFraction).coerceAtMost(railHeight())
    private fun travel()=(railHeight()-thumbHeight()).coerceAtLeast(0f)
    private fun thumbTop()=dp(6f)+travel()*progress

    fun update(fraction:Float,visible:Float,shown:Boolean){
        if(!isDragging){
            progress=fraction.coerceIn(0f,1f)
            visibleFraction=visible.coerceIn(0f,1f)
        }
        available=shown
        visibility=if(shown)VISIBLE else INVISIBLE
        invalidate()
    }
    override fun onDraw(canvas:Canvas){
        super.onDraw(canvas)
        if(!available||railHeight()<=0f)return
        val cx=width/2f
        paint.color=track
        canvas.drawRoundRect(cx-dp(1.5f),dp(6f),cx+dp(1.5f),height-dp(6f),dp(2f),dp(2f),paint)
        paint.color=accent
        val half=dp(if(isDragging)5f else 3.5f)
        val top=thumbTop()
        canvas.drawRoundRect(cx-half,top,cx+half,top+thumbHeight(),half,half,paint)
    }
    override fun onTouchEvent(event:MotionEvent):Boolean{
        if(!available)return false
        when(event.actionMasked){
            MotionEvent.ACTION_DOWN->{
                parent.requestDisallowInterceptTouchEvent(true)
                val top=thumbTop()
                grabOffset=if(event.y in top..(top+thumbHeight()))event.y-top else thumbHeight()/2
                isDragging=true
                seek(event.y)
                return true
            }
            MotionEvent.ACTION_MOVE->{if(isDragging)seek(event.y);return true}
            MotionEvent.ACTION_UP,MotionEvent.ACTION_CANCEL->{
                if(isDragging && event.actionMasked==MotionEvent.ACTION_UP)seek(event.y)
                isDragging=false;onJump(progress,false,event.y.toInt())
                parent.requestDisallowInterceptTouchEvent(false)
                invalidate()
                performClick()
                return true
            }
        }
        return true
    }
    private fun seek(y:Float){
        progress=if(travel()>0f)((y-dp(6f)-grabOffset)/travel()).coerceIn(0f,1f) else 0f
        onJump(progress,true,y.toInt());invalidate()
    }
    override fun performClick():Boolean{super.performClick();return true}
}
